# Validation results — audited 8 September 2026

This page records checks on the historical example. Bed Games is the current
bundled example. To repeat the image-specific historical checks, point
`CUTTR_LEGACY_EXAMPLE_DIR` at a local copy of the archived `example.psd` and
`example.cuttr`.

## Complete pixel preservation and automatic outlines

The preservation update passes 63 Python regressions, 18 island/preservation
WPF checks, and the existing 35 outline/preview WPF checks. The isolated Release
build in `artifacts/preservation/app` compiles without warnings or errors.

The saved real example reuses all 53 SAM requests. Its 55 labeled cuts plus five
`unlabeled` remainders preserve all 7,308,592 visible source pixels exactly once:
5,665,454 assigned pixels and 1,643,138 previously unassigned pixels. Verification
compares actual output PNG channels and coordinates against the sources, checks
complete coverage and exclusive ownership, and repeats after portable reload.
Processing prepares outline data automatically. The synthetic regressions also
verify that alpha-1 details survive large feather radii, remainders stay unchanged,
and export reuses saved outline assets without recalculation.

Evidence: `artifacts/separation/report.json`, `artifacts/islands/ui-report.json`,
`artifacts/islands/ui.png`, and `artifacts/ui-outline/report.json`.

Validated on Windows with .NET 8.0.424, Python 3.13.0, PyTorch 2.10.0+cu128,
Transformers 5.16.1, and an RTX 3070 Laptop GPU with 8 GB VRAM.

## Passed checks

- Release build: zero warnings and zero errors.
- Python dependency check: no broken requirements.
- `tests/test_project_rules.py`: all 10 regression tests passed.
- `tests/test_audit.py`: all 11 additional integrity and PSD-compositing regressions passed.
- `tests/test_lifecycle.py`: complete real-model lifecycle passed.
- WPF `--self-test`: all 24 application lifecycle checks passed.
- WPF `--audit-test`: all 16 audit checks passed.
- WPF `--review-test`: all 17 final control and recovery checks passed.
- Final `example/example.cuttr` and `example/example-output.psd` were compared:
  all exported groups, layer names, offsets, and RGBA pixels match the project.

The real-model test imports the original PSD, checks every imported raster channel
against the PSD, runs all requested prompts, checks that cuts retain original RGB
and never add opacity, exports a PSD, reopens it, and compares its layer pixels.
It then saves and reopens the portable project, replaces `left leg` with `clothing`,
processes again, verifies removal of the old outputs, and exports the amendment.
Only four prompts were generated on amendment; the other 49 were reused.

The WPF tests exercise actual application commands and the prompt textbox, socket,
folder, and mask-preview event handlers. They also cover protected source nodes,
mode switching, zoom, pan, node movement, duplication, deletion, prompt amendments,
save/load, exports, cancellation, and worker restart with cached masks.

## Example results

The requested graph has five source nodes, two prompt-list nodes, five connections,
and 53 per-layer prompt requests. SAM 3 produced 46 cut layers. Peak PyTorch-reserved
GPU memory was 2166 MiB, approximately 2.12 GiB. This excludes other programs and
the GPU driver's memory.

No mask reached the default 25% confidence threshold for these requests:

- `latex / hips`
- `sport / hips`
- `sportX / hips`
- `schoolUniform / hips`
- `schoolUniform / left foot`
- `schoolUniform / right foot`
- `schoolUniform / right hand`

These requests remain in the graph and output review as **no mask**. They are not
replaced by empty layers or invented pixels. Semantic mask quality, including
anatomical left/right and overlapping parts, requires visual review before rigging.

## UI testing limitation

Rendered WPF screenshots were inspected. The external Windows automation helper
misidentified the Cuttr process as another application and failed after window
refresh, app restart, and helper reset. Its returned error was:

```text
window id 2761270 no longer belongs to C:\Users\MSI\AppData\Local\Programs\SocialButterfly\SocialButterfly.App.exe; current owner is C:\Users\MSI\AppData\Local\Programs\SocialButterfly\SocialButterfly.App.exe
```

Consequently, these results do not claim an external physical mouse-and-keyboard
walkthrough or manual interaction with native file dialogs. UI validation used
the WPF test harness, real event handlers, actual worker operations, and rendered
screenshots. No finite test suite establishes that an application is bug-free.

## Evidence

- `artifacts/project-rules.log`
- `artifacts/audit-regressions.log`
- `artifacts/ui-audit/report.json`
- `artifacts/ui-audit/nodes.png`
- `artifacts/lifecycle/report.json`
- `artifacts/ui-lifecycle/report.json`
- `artifacts/ui-review/report.json`
- `artifacts/ui-lifecycle/source.png`
- `artifacts/ui-lifecycle/nodes.png`
- `artifacts/ui-lifecycle/output.png`
- `artifacts/ui-review/final-nodes.png`

The prepared deliverables are `example/example.cuttr` and
`example/example-output.psd`. The original `example/example.psd` remains intact.
