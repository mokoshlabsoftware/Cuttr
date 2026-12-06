# Speeding up output conversion: CPU threads, processes, and GPU

> Historical investigation, superseded by [the implemented output-cut job queue](output-conversion.md). The source-level benchmark was cancelled after clarifying that scheduling and progress must refer to exported Photoshop cuts. Earlier two-worker proposals below are not the current implementation.

Assessment: 9 September 2026. Status: proposal with local CPU experiments; production parallelism and GPU ports are not implemented by this assessment.

## Recommendation

Keep one GPU owner for SAM inference and prototype a **bounded CPU process pool for curve work**, starting with two workers. Test ordinary threads on individual numerical or image operations, rather than wrapping the entire current conversion in a thread pool. Consider GPU acceleration next for large dense mask operations, if measurements show that they dominate after CPU improvements.

The first implementation target should be final part-boundary fitting after ownership is fixed. This directly addresses the screenshot's `Fitting part boundaries / sport / forearm` stage and offers independent work within a single slow source. A later step can overlap GPU inference for the next source with CPU finishing of the previous source.

## What the screenshot establishes

The supplied image shows 116 displayed output parts, `1/12 layers completed`, `1/14` in the current fitting stage, and 1:10 elapsed. The layer percentage measures completed sources, not elapsed work or remaining time. It does not justify multiplying 70 seconds by 12: source complexity and cache reuse vary.

The memory label says **5.7 / 8.0 GiB free**. It reports memory availability, not GPU utilization; free VRAM alone cannot establish whether GPU compute is idle or whether a GPU rewrite would help. The stage name and current implementation identify this particular stage as CPU work. This assessment did not process the user's BlueHair project or measure its GPU utilization.

The local machine has an Intel Core i7-10870H, 8 physical cores / 16 logical processors, approximately 64 GiB system RAM, and an RTX 3070 Laptop GPU. The checked environment uses CPython 3.13.0 with the GIL enabled, NumPy 2.5.3, SciPy 1.18.1, and PyTorch 2.10.0+cu128. These are observations of this machine, not proposed minimum requirements.

## Evidence from the current implementation

The earlier cached-SAM `schoolUniform` experiment improved from 44.7 to 27.3 seconds after eliminating repeated work. All nine output cuts retained identical geometry, masks, and normal/outlined pixels. Those are single cProfile runs on the bundled example, not timings of BlueHair or an end-to-end application benchmark. See [conversion changes](output-conversion.md).

The latest saved profile contains these cumulative times:

| Function | Time | Implication |
| --- | ---: | --- |
| `trace_region` | 6.00 s | Edge walking and cubic fitting deserve CPU parallelism or compiled-loop experiments. |
| `rasterize` | 5.98 s | Curve sampling and polygon filling are another substantial CPU cost. |
| `deepcopy` | 4.12 s | More processes will not automatically remove coordinator copying. |
| `outlined_entries` | 3.99 s | Some dense mask work is a plausible later GPU target. |
| `transfer_spans` | 2.76 s | Exact curve provenance must survive any replacement. |
| `png` | 1.18 s | File encoding is secondary in this sample. |

These rows **overlap**: for example, outline preparation calls rasterization. Do not sum them. The run includes import overhead and profiler overhead. The underlying logs and comparison script are local diagnostic artifacts under `artifacts/output-progress-baseline/`, not a required application dependency.

## Local threads-versus-processes experiment

A diagnostic harness ran `trace_region` followed by `rasterize` for the nine real
`schoolUniform` output masks at 1,418 × 2,682 pixels. Each executor processed the
same jobs once for startup/warm-up and three more times for warm measurements.
Inputs used read-only memory-mapped arrays. Each job returned its full geometry
and a raster digest, so process timings include geometry serialization and IPC.
Native math threads were limited to one for all configurations.

| Execution | First batch | Median of three warm batches | Warm time reduction vs serial |
| --- | ---: | ---: | ---: |
| Serial | 8.95 s | 9.01 s | — |
| Two threads | 8.42 s | 8.31 s | 7.8% |
| Two processes, Windows spawn | 8.30 s | 7.75 s | 14.0% |

Every run produced matching vertex/control coordinates, boundary kinds and raster
digests; randomly generated IDs were excluded from the geometry comparison.
The first process batch includes child startup; it is not a cold-disk benchmark.
Configurations ran in a fixed order on the live desktop. Thermal state, OS cache
and other application activity were not controlled, so these modest differences
need confirmation before a production choice.

A separate serial timing pass found one job took **5.84 seconds**, about 64% of
that pass's 9.08 seconds. This demonstrates a scheduling limit: adding workers
cannot split that job automatically. Profile its contour sampling/filling and
tracing, consider smaller *independent* contour work or compiled loops, and avoid
breaking hole parity or boundary topology merely to create more tasks.

This experiment excludes SAM, ownership, source-region matching, span transfer,
outline preparation, PNG output and UI publication. It is evidence that bounded
CPU concurrency is worth a prototype, **not** a measured 14% improvement for the
whole conversion or a comparison against a GPU implementation. No GPU port was
benchmarked. The earlier 27.3-second cProfile figure is a different workload and
measurement method; do not subtract these times from it.

Local reproduction: run `.venv/Scripts/python.exe artifacts/conversion-parallelism/benchmark.py`.
The harness reads `artifacts/output-progress-baseline/after.cuttr` from the prior
example experiment. Its [script](../artifacts/conversion-parallelism/benchmark.py),
[raw results](../artifacts/conversion-parallelism/report.json) and
[individual task timings](../artifacts/conversion-parallelism/task-times.json)
are diagnostic artifacts retained in this workspace; they may be absent in a fresh checkout.

## Where each approach fits

| Work in the pipeline | Present execution | Candidate | Constraint |
| --- | --- | --- | --- |
| SAM encoding and prompt masks | PyTorch CUDA; cached evidence when available | Keep one GPU owner; investigate batching only with separate evidence | Multiple Python workers loading SAM would duplicate model state and compete for VRAM. |
| Source and part contour tracing | NumPy plus Python edge dictionaries, loops and small least-squares fits | CPU processes first; compiled loops later | Ordinary threads cannot parallelize all of this Python work in the installed runtime. |
| Ownership and editable part reconciliation | CPU masks and ordered decisions within a source | Independent sources; retain a per-source ownership barrier | Competing prompts cannot each decide their own ownership independently. |
| Final fitting and span transfer | CPU, one ready part at a time | Independent part jobs after ownership | Workers read the same finalized ownership and source geometry. |
| Rasterization | NumPy sampling plus Pillow polygon filling in bounded tiles | Measure threads and processes; compiled CPU path before a rasterizer rewrite | Hole parity, alpha edges, sampling and rounding must match. |
| Outline distance transforms and mask arithmetic | SciPy / NumPy / Pillow | Bounded threads or a GPU kernel chain | Transfers and temporary buffers can outweigh compute savings. |
| PNG encoding and asset reads | Pillow / filesystem | Small thread pool if independently worthwhile | Storage and memory bandwidth can become the limit. |
| Hashing, manifest copies and assembly | Coordinator Python | Reduce redundant work | Duplicating this work in children can make conversion slower. |

### Ordinary CPU threads

NumPy documents that many operations release the GIL and can execute concurrently, while shared mutable arrays require care. That makes threads worth measuring for suitably large native operations, but does not establish that every Pillow/SciPy call or a mixed Python geometry routine scales. Use read-only inputs and separate output buffers. See [NumPy thread safety](https://numpy.org/doc/stable/reference/thread_safety.html).

For the current edge walker, adding `ThreadPoolExecutor` around `process_all` is a poor first design. It mixes Python loops, mutable engine caches, progress state, asset generation and GPU state. Even a thread-safe numerical kernel does not make the complete `Engine` thread-safe.

### Separate CPU processes

`ProcessPoolExecutor` bypasses the GIL but serializes arguments and results. Windows uses spawn: children start fresh interpreters, and submitted functions must be importable. Use module-level CPU job functions in a module that does not initialize SAM. Keep a persistent pool so startup is amortized, and send small task descriptions rather than the whole document or engine. See [Python executors](https://docs.python.org/3.13/library/concurrent.futures.html#processpoolexecutor) and [multiprocessing start methods](https://docs.python.org/3.13/library/multiprocessing.html#contexts-and-start-methods).

Memory-mapped arrays or explicitly managed shared memory can share immutable masks/alpha. Children still allocate private tracing structures and output geometry. Return geometry or private artifact paths, then let the coordinator merge results. Benchmark serialization and assembly as part of the operation; a fast child computation alone is insufficient.

### GPU acceleration

Our first GPU experiment should be a sequence of dense mask operations, such as outline distance transform → coverage calculation → alpha multiplication, with buffers retained on the device across that sequence. A port of irregular edge walking, recursive fitting and Python geometry objects is a much larger change and has no measured advantage here.

SciPy's current distance-transform documentation lists experimental CuPy GPU support but **does not list PyTorch GPU support** for that function. Passing a CUDA tensor to the existing call is not a drop-in solution. A CuPy experiment adds dependency, packaging and memory-accounting work; it needs the installed-version compatibility check and CPU-output comparisons. See [SciPy distance transform support](https://docs.scipy.org/doc/scipy/reference/generated/scipy.ndimage.distance_transform_edt.html).

PyTorch CUDA work is asynchronous. Time GPU experiments with CUDA events or deliberate synchronization and include upload/download time. Extra streams require explicit dependencies and buffer lifetime management. Pinned memory can enable useful asynchronous transfers, but should be bounded. See [PyTorch 2.10 CUDA semantics](https://docs.pytorch.org/docs/2.10/notes/cuda.html#asynchronous-execution).

The existing `gpu_stage` budget limits PyTorch allocations and leaves desktop headroom. A separate CuPy allocator would require a coordinated total budget; the current PyTorch limit must not be treated as protection against every allocator. Retain a CPU path when GPU memory is unavailable. Increasing inference concurrency is a separate experiment from accelerating conversion of cached masks.

## Proposed execution design

```mermaid
flowchart TD
    A[Immutable request snapshot] --> B[Coordinator: cache lookup and one SAM GPU owner]
    B --> C[Final source masks and ownership]
    C --> D[Bounded CPU queue: independent part jobs]
    D --> E[CPU process 1]
    D --> F[CPU process 2]
    E --> G[Coordinator: stable assembly and source validation]
    F --> G
    G --> H[Finish outlines and count completed source]
    H --> I[Publish completed result]
```

Start with the final fitting loop in `Engine.process_all`: each job receives the owned mask, source alpha, relevant source regions, fitting settings and stable part ID. Preserve original-region matching, exact-boundary reuse, and transferred-span generation together. This is more useful than parallelizing tiny least-squares calls individually.

The coordinator owns caches, manifest mutation, output order and protocol output. Use completion notifications to update progress promptly; merge by existing source/part order rather than completion order. Preserve existing region and vertex identities when reusing geometry. New IDs must remain unique and all transferred references valid; scheduling must not change ownership or exported stacking order.

Later, split `process_all` into inference and CPU-finishing stages. The GPU can prepare source B while children finish source A. Keep only a small number of sources in flight. Regions-only requests, incremental reuse and outline-only updates need explicit paths through this scheduler; forcing all requests through expensive worker startup would undo cache benefits.

Do not launch per-layer and per-part pools together. One shared bounded queue avoids multiplying workers. Start with two CPU workers; test four before enabling a larger count. Limit native math threads in those children, otherwise each process may create its own inner thread team. Keep the main GPU owner's settings separate from CPU child tuning.

## Memory, cancellation and progress

A 10-megapixel layer needs roughly 9.5 MiB per bool/uint8 plane, 38 MiB per RGBA or float32 plane, and 76 MiB per float64 distance plane. These are individual buffer sizes, **not job memory estimates**: multiple temporaries, contours, Python dictionaries, decoded images and IPC copies coexist. Measure peak resident memory for the entire process tree. Even on this 64 GiB machine, cap queued and active jobs by measured memory as well as CPU count.

Keep source arrays read-only and worker output assets unique. Release shared buffers only after all consumers finish. Avoid submitting every full-resolution mask up front; apply backpressure when the CPU queue fills.

The existing app cancels by killing the worker process tree. Any pool implementation must verify that all descendants exit, no stale result reaches a restarted request, and shared-memory handles/private files are reclaimed. Executor cancellation alone only cancels work that has not started; running work requires an explicit strategy. See [executor shutdown semantics](https://docs.python.org/3.13/library/concurrent.futures.html#concurrent.futures.Executor.shutdown).

Continue counting a source only when its fitting, pixels, outlines and validation are complete. If part jobs complete out of order, `3/14 parts` should mean three completed parts, not the ordinal of whichever future was inspected. Distinguish queued, running and completed work internally; keep the user-facing status short. Do not replace the previous usable output until the operation succeeds under the existing request/revision rules.

## Implementation and acceptance plan

| Step | Deliverable | Gate before proceeding |
| --- | --- | --- |
| 1 | Stage timers and controlled baselines on the actual large project | Separate cached conversion, uncached SAM, outlines, serialization and UI application time. |
| 2 | Pure final-part job and serial reference path | Existing geometry, ownership, edit, outline and portable-project tests pass unchanged. |
| 3 | Persistent two-process implementation; optional two-thread comparison | Whole-conversion improvement, bounded memory, successful cancel/restart and stable output. |
| 4 | Four-worker trial and CPU/GPU pipeline overlap | Better whole-operation performance than two workers without interactive stalls or VRAM regression. |
| 5 | Optional GPU dense-mask prototype | Gains remain after transfers; output-equivalence and memory-budget checks pass. |

Use at least three timed warm runs, with separate startup measurements. Alternate executor order in a follow-up to reduce thermal/cache bias. Record CPU load, process-tree memory, GPU utilization, free/allocated/reserved VRAM, worker queue depth, generated/reused masks, changed sources and output count. For the app, stop the user-visible timer after the result is applied and images are ready, not just when the last child returns.

Test cached full rebuild, unchanged processing, one edited source, outline-only edits, one very complex layer and many small layers. The last two expose different scheduling limits. Check normal pixels, outlined pixels, alpha preservation, holes and faint islands, no duplicate ownership, authored curves and transferred spans, folders/visibility/order, save/reload, cancellation and worker failure. CPU parallelism should preserve existing output exactly, allowing newly generated IDs to differ while references remain valid. A GPU numerical difference needs an explicit decision and tests; do not silently relax pixel fidelity.

A proposed release gate is at least **20% lower median whole-conversion time on the target large cached project**, no meaningful regression on cache hits, and successful memory/cancellation checks. This is a target, not a predicted result. If only 70% of the operation could be parallelized perfectly, two workers would give at most 1.54× overall speed and four at most 2.11×, before coordination costs. More cores cannot eliminate serial copies, validation or a single oversized task.

## Code map

- [Worker pipeline](../backend/worker.py): `process_output`, `process_all`, `outlined_entries`, `serve`.
- [Geometry routines](../backend/regions.py): `trace_region`, `_fit`, `rasterize`, `transfer_spans`.
- [Editable ownership](../backend/region_editing.py): `source_prompt_regions`, `editable_parts`.
- [Outline operations](../backend/outline.py): `adjusted_mask`.
- [GPU budget](../backend/gpu_budget.py): `gpu_stage`.
- [App worker bridge](../src/Cuttr.App/WorkerClient.cs): request gate, progress and process-tree cancellation.

PSD writing/compositing is a separate operation with different dependencies; see [export performance audit](export-performance-audit.md). The proposal above addresses conversion into output cuts.
