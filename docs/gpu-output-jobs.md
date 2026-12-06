# CPU/GPU output jobs and implementation audit

Implemented 9 September 2026. The scheduling unit remains one exported Photoshop pixel layer. This extends the shared CPU job pool rather than giving every CPU process its own CUDA context.

## Pipeline

1. A CPU process fits the final boundary, preserves transferred source curves, rasterizes the Bezier coverage, renders the normal cut, and prepares that same coverage for outlining.
2. It writes two uncompressed 8-bit planes into the conversion's private temporary directory. The process can then take another CPU job.
3. A single GPU owner thread in the parent backend uploads those planes, computes expansion, feathering and final alpha, and downloads the two finished planes. Intermediate arrays remain on the GPU throughout these operations.
4. A CPU process samples the original source colors, encodes the outlined PNGs and removes the temporary planes. Only then does the cut count as complete.

The CPU and GPU stages share bounded scheduling slots and RAM estimates. Completion callbacks transfer a slot to the next stage. Output records are assembled by stable IDs in their original order. Unchanged cached outlines bypass the pipeline. Very small images (under 256 Ä‚â€” 256 pixels in area) retain the direct CPU path.

## GPU ownership and memory

SAM and dense mask processing share a reentrant GPU lock in the parent. This includes SAM's token, score and mask tensor work, not just its model forward call. CPU geometry processes do not load CuPy or create CUDA contexts.

Each GPU mask job checks current free VRAM after releasing unused PyTorch cache. Its private CuPy pool is capped at the smallest of 2 GiB, 35% of device memory, and free memory minus 768 MiB. Admission estimates include the distance transform's square padding and blur prefix arrays. The pool is released after the job so SAM can use that memory. The memory cap also protects against estimates being too low.

Insufficient headroom routes the job to CPU encoding with the untouched input planes. Missing CUDA, kernel compilation failures or allocation failures disable further GPU attempts for the current conversion and preserve CPU processing. Subsequent conversions may try again. `CUTTR_GPU_MASKS=0` forces the original CPU route for troubleshooting. The terminal reports GPU and CPU-fallback counts.

## Pixel compatibility

Expansion uses CuPy's exact Euclidean distance transform with double-precision distances and the original fractional coverage formula. The no-foreground case explicitly reproduces SciPy's virtual-background convention; a completely empty mask stays empty.

Feathering uses three extended-box passes per axis with Pillow's float32 radius calculation, fixed-point weights, edge replication and per-pass rounding. Prefix sums keep work independent of the chosen radius. A generic Gaussian filter was not substituted because that could change edge pixels. Final alpha uses integer multiplication and division by 255, matching `ImageChops.multiply`. Original mask coverage is restored with a maximum so faint and thin source details survive.

Curve fitting, ownership reconciliation, antialias rasterization, normal-cut rendering and PNG encoding remain on the CPU. This change specifically accelerates the dense outline-mask stage.

Implementation references: [CuPy distance transform](https://docs.cupy.dev/en/stable/reference/generated/cupyx.scipy.ndimage.distance_transform_edt.html), [Pillow 12.3 blur behavior](https://github.com/python-pillow/Pillow/blob/12.3.0/src/libImaging/BoxBlur.c), and [CUDA transfer guidance](https://docs.nvidia.com/cuda/cuda-c-best-practices-guide/index.html#data-transfer-between-host-and-device).

## Audit and recovery

The audit covers live CUDA pixel equality, fractional radii, holes, faint pixels, empty/solid masks, one-pixel dimensions, maximum feathering, insufficient VRAM, injected allocation failure, missing CUDA, and the shared SAM lock. Pipeline tests use actual CPU processes and the GPU, exercise forced CPU fallback, preserve cut order and pixels, and verify temporary cleanup. Cancellation is checked after real GPU execution and must stop the parent and CPU descendants.

Two scheduling issues were corrected during implementation: ready futures are detached before callbacks can submit and drain more stages, preventing duplicate completion handling; both executors are shut down even if one shutdown fails. Once CUDA is disabled for a conversion, new jobs skip unnecessary GPU handoff files. Windows worker counts also respect the process executor's platform limit.

The existing application Cancel action kills the backend process tree. Temporary handoff files from a forcibly killed process remain inside its generated session until that session is removed when the application closes; they are never added to a saved project. Normal completion and handled failure remove the conversion's temporary directory.

## Dependencies

The project environment and setup requirements now include `cupy-cuda12x` 14.2.0 and pinned CUDA runtime component wheels. These allow CuPy execution without a separate system CUDA Toolkit installation. The existing PyTorch CUDA 12.8 environment remains installed. PyTorch is imported before CuPy so Windows resolves compatible CUDA DLLs before CuPy runtime discovery. A fresh-process regression verifies that a mask operation can be followed by a correct PyTorch matrix operation; the reversed import order was found to break that operation and was corrected. Missing optional runtime support falls back to CPU at execution time.

## Recorded project audit

A rebuild using the saved BlueHair CPU reference produced 116 output layers with identical decoded normal/outlined pixels, masks, geometry, metadata and ordering. 102 cuts used GPU mask processing, two used the CPU memory fallback, and the remaining cuts needed no GPU stage. Temporary files were cleaned. The original saved project was untouched. Evidence: `artifacts/gpu-output-audit/report.json`.

The application build succeeded with zero warnings and errors. Live CUDA tests cover numeric parity and PyTorch interoperability; process tests cover cancellation after actual CUDA execution. Two older island tests were updated to honor the already-established ASCII naming contract for save/export, retaining their full geometry, pixel and cut-state assertions. No naming behavior was changed by this implementation.

Final validation: all 137 Python tests passed (`artifacts/gpu-full-tests.log`); dependency consistency passed (`pip check`); the Release application build succeeded with zero warnings/errors (`artifacts/gpu-build.log`). The runnable build is `artifacts/gpu-cut-build/Cuttr.App.exe`.
