# PSD export audit — 2026-09-09

Export PSD now writes one outlined PSD at the selected filename. Previously the
UI requested `export_pair`, which saved and verified a separated PSD, prepared
outlines, and then saved and verified a second PSD. The new `export_outlined`
request prepares outlines and performs one save/verification. It preserves the
existing atomic replacement of the destination. The source project is unchanged.

## Remaining save cost

The screenshot's “Writing Photoshop layers and composite” status covers
`PSDImage.save()`. The installed psd-tools implementation generates the merged
preview automatically when saving a newly built layer structure. Its compositor
uses canvas-sized NumPy arrays for blending; this stage is CPU/memory work.

A local cProfile run used 116 semitransparent 128×128 pixel layers in eight groups
on a 2048×2048 canvas. Optional compositor imports were warmed before profiling.
Saving took **10.466 seconds**, of which **10.375 seconds** was compositing.
Writing/compressing the file accounted for only a small fraction of this run.
This synthetic measurement establishes the bottleneck; it does not predict the
export time of the user's BlueHair project or measure its improvement.

Removing the extra PSD eliminates one whole construction/compositing/write/verify
pass. The remaining compositor can still take considerable time on large canvases.
A further optimization would require a bounded-area compositor for the generated
normal-blend RGBA layers, with pixel fidelity and group/visibility tests before
replacing the library path. This audit does not change compositing semantics.

## Validation

- 35 backend tests passed across outline, island separation, artifact cleanup,
  and preservation. Export tests check one output file, outlined pixels, offsets,
  order, visibility, project immutability, and preservation of an existing
  destination when outline preparation fails.
- The WPF app builds with zero warnings/errors; its outline UI harness passes,
  including a real worker export to a fresh directory containing exactly one file.
- The repository localization audit stops at the existing unrelated `OPly01`
  identifier because it is outside the audit's uint-backed ID range.
- The separate islands UI harness fails before reaching export at “Prepared
  outlines load immediately even with preview off,” including after regenerating
  its fixture. Its new export assertion has therefore not been exercised; the
  outline UI harness above covers the same application export command.
