# Whole-layer CPU parallelism benchmark

> Historical investigation, superseded by [the implemented output-cut job queue](output-conversion.md). The source-level benchmark was cancelled after clarifying that scheduling and progress must refer to exported Photoshop cuts. Earlier two-worker proposals below are not the current implementation.

9 September 2026. This experiment evaluates assigning independent source layers
to CPU workers. It does not change application scheduling or enable GPU inference.

## Workload and timing boundary

The input is the saved `BlueHair_004_toCut.cuttr` project: 12 active source layers,
133 saved results and 116 saved output cuts. It contains saved SAM masks and
editable source/part geometry. The benchmark loads a private asset copy and
snapshots the backend code so ongoing application work cannot change the code
halfway through the experiment.

Each job rebuilds one complete source using `Engine.process`, including ownership,
editable part reconciliation, final boundary fitting, span transfer, rendering,
outlines and layer build hashes. The input's final-output build records, rendered
cut hashes and prepared outline stamps are removed from every trial. Saved SAM
evidence and source geometry remain available, as they are during cached output
conversion. Each job must report zero generated SAM masks and one rebuilt source.

The experiment uses Windows-spawned CPU **processes**, not Python threads, with
1, 2, 4 and 8 workers. CUDA is hidden from these processes and a model-loading
attempt fails the benchmark. Each process has one native math thread to avoid
nested CPU thread pools. The pool persists across three trials per configuration;
initialization/import time is measured separately and all workers signal readiness
before timing conversion.

Timed work includes job JSON reading, the complete layer conversion, private
asset/result writes, task dispatch and completion, combined-document assembly,
and combined JSON serialization. One-time archive verification and task slicing,
pool startup, and post-run fidelity hashing are reported separately or excluded.
The stopwatch does not include WPF publication, PSD export or SAM inference.

All configurations use the same compact per-layer job inputs and existing source
order. Thus **the one-worker measurement is the serial baseline for this proposed
job design**, not a direct measurement of the unmodified application's document-
wide copying/validation overhead. Comparing worker counts isolates concurrency
within that design; it must not be described as the shipped app's speedup.

## Correctness and resource measurements

After each timed run, decoded normal/outlined image and mask digests, output
metadata/order, source and part geometry, transferred spans and metrics are
compared with the first one-worker run. Generated region/vertex IDs and asset
paths are excluded where appropriate; coordinates and boundary kinds must match.
Verification is outside the conversion timer and completes before the next run.

Memory is sampled every 250 ms for the parent and all benchmark descendants.
Private memory is the sum of Windows private committed bytes; it is not the same
as physical RAM consumption. Summed resident working sets are also recorded and
can count shared pages more than once. Available system RAM is recorded separately.

This is a live-desktop experiment. Other applications, thermal limits and storage
cache are not controlled. Configurations run in a fixed order, so report all
three samples and their median rather than interpreting small differences as
conclusive. A single exceptionally large source remains a scheduling limit even
with many workers.

## Reproduction and local evidence

The reusable harness is [tools/benchmark_layer_parallelism.py](../tools/benchmark_layer_parallelism.py):

```powershell
.venv/Scripts/python.exe tools/benchmark_layer_parallelism.py --input C:/path/project.cuttr --workers 1 2 4 8 --trials 3
```

It writes timestamped backend snapshots, private inputs/outputs, per-layer logs,
manifests, environment metadata and a JSON report under
`artifacts/whole-layer-benchmark/`. These generated artifacts are ignored by Git.
The source archive is read only and the running app's session is not used.

See [CPU/GPU proposal](output-conversion-parallelism.md) for the architectural
options and the earlier, different experiment that split parts within one layer.
