# Output conversion jobs

Updated 9 September 2026. An **output layer** is one pixel cut exported to Photoshop. A source image may produce many output layers; its output folder is not a scheduling unit. The saved BlueHair example has 12 active sources and 116 output layers.

## Scheduling

`backend/cut_jobs.py` supplies one dynamically fed CPU worker pool per conversion. Independent cuts go to available workers, including cuts from different sources. Capacity follows the CPUs available to the process: this machine exposes 16 logical processors on 8 physical cores. A memory estimate limits simultaneous full-resolution work to a budget derived from available RAM. Very small jobs run directly to avoid process overhead.

Workers are separate Python processes so geometry loops can execute concurrently despite the Python GIL. Each child uses one native math thread, does not load SAM, and does not create a CUDA context. There is no fixed two-worker limit. Worker completion order does not change Photoshop layer order.

Mask ownership and edited-part reconciliation must resolve competing cuts within a source before final cuts can run independently. Baseline part-boundary tracing also uses the shared pool. Each final-cut job fits its boundary, preserves source curve spans, rasterizes that final Bezier region into the visible mask, renders the cut, and prepares its outlined assets. Its binary ownership mask remains separate. The coordinator can prepare the next source while earlier final-cut jobs finish. Source preparation and SAM inference still have ordered stages; this is not a claim that every conversion step runs in parallel.

Matching source build records and unchanged outline assets skip cut dispatch entirely. Rebuild preparation copies only the current source's result and geometry collections instead of repeatedly copying every source's detailed geometry.

## Progress and cancellation

The status bar counts completed **output layers**, including reused cuts. A cut completes after its outlined assets are ready. While ownership and cleanup are still discovering the final set, it shows the completed count with an indeterminate bar. Once discovery finishes, it shows a percentage and count such as `40% Ä‚â€šĂ‚Â· 46/116 output layers completed`. Stage details remain separate. Percentages count cuts, not remaining time; differently sized cuts take different amounts of work.

The application publishes the document only after all jobs succeed, and preserves output ordering and visibility. Cancel stops the backend process tree, including its CPU children. Failures preserve the previous application document. Normal completion removes temporary shared geometry files and closes the pool.

## CPU and GPU together

Output conversion now combines the CPU cut pool with a shared GPU mask queue. CPU workers fit curves and prepare antialiased coverage; the GPU computes distance-based expansion, Pillow-compatible feathering, and final outline alpha; CPU workers then encode the images. Small cuts and unavailable or memory-limited GPU work use the CPU implementation. Completed-cut counters advance after encoding, preserving the same output ordering and transactional publication.

See [GPU implementation and audit](gpu-output-jobs.md) for memory limits, fallback behavior and validation.

## Validation

The spawned-worker tests compare pixels, masks, curves, ordering and metrics, exercise child failure and process-tree cancellation, and check input immutability. Incremental tests verify cached cuts and completion counters. The WPF `--output-progress-test` harness checks percentage, unknown totals and cancellation display. No throughput claim or benchmark matrix is required to use this queue.

The saved BlueHair project was rebuilt with the queue: all 116 outputs matched the existing serial reference for decoded normal/outlined pixels, masks, geometry, metadata and order, treating an omitted optional false flag as equivalent to explicit false. No SAM masks were generated, and the original project was unchanged. The local report is `artifacts/cut-job-validation/report.json`.

The application build and the seven progress-display checks passed. The current CPU/GPU implementation passes all 137 Python tests; see the [GPU audit](gpu-output-jobs.md) for current validation and recovery behavior.
