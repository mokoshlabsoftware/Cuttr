# PSD export with editable layer masks

Status: implementation plan. No application behavior is changed by this document.

## Feature

Add **Export settings** immediately beside **Region acquisition settings** in the
toolbar. Export each output layer as a padded crop of its full original source
layer, with a separate Photoshop pixel mask generated from the final Bézier
region. Disabling or painting the mask in Photoshop reveals the retained source
pixels around the cut.

Use a **padded bounding box** for the first implementation. Padding changes how
much hidden artwork is retained; it does not enlarge the visible region.

## Controls and persistence

| Control | Default | Behavior |
| --- | --- | --- |
| Export with mask | Enabled | Writes original cropped pixels plus an editable PSD layer mask. Disabled uses the existing baked-alpha export. |
| Mask ring (px) | 100 | Integer padding of at least 100 source pixels on each side of the crop. Enabled only while Export with mask is checked. |

Interpret “if this is visible” as the checkbox being checked. Keep the Mask ring
field visible but disabled when unchecked, retaining its last valid value.
Use 100 px as the default and required minimum. Propose a validated range of
100–4096 source pixels; clamp the resulting crop to source bounds. At source
edges, available padding may be less than 100 px; do not synthesize extra pixels.
Reject values below 100, fractions, overflow, and invalid text with a visible
inline error.

Use a compact popup matching the acquisition and Bézier settings controls.
Provide accessible names, keyboard focus, and dismissal on Escape, outside click,
and window deactivation. Verify placement at the minimum supported window width.
Put explanatory copy in compact `?` help icons with hover and keyboard-focus
tooltips, following `AGENTS.md`. Suggested help:

- Export with mask: “Keep original pixels behind an editable Photoshop layer mask.”
- Mask ring: “Extra source pixels kept on each side of the region's bounding box.”

Persist document-wide `exportWithMask: true` and `maskRing: 100`, represented by
`Document.ExportWithMask` and `Document.MaskRing`. Use the same defaults for new
documents and older projects missing these fields, and preserve explicit false
and valid ring values. Normalize any legacy saved ring below 100 to 100 on load;
reject below-minimum values in new edits and export requests. Include both fields
in save/load and undo/redo. Mark changes as
project edits without marking SAM acquisition or output geometry stale. A ring
edit should require only new export crops, with no inference or curve refit.

Validate independently in the UI and worker; Python must reject booleans as ring
integers. While masking is off, ignore uncommitted invalid ring text and retain
the last valid serialized value. While on, invalid input blocks export and saving
the pending settings. Disable editing while a worker operation owns the document.

## Existing implementation and integration points

- `src/Cuttr.App/MainWindow.cs` constructs the toolbar and sends
  `export_outlined` from `ExportTo`.
- `MainWindow.MaskSettings.cs` owns the acquisition popup and current output
  outline/feather controls. Add a dedicated `MainWindow.ExportSettings.cs` for the
  new popup; refresh and validate it through the existing window lifecycle.
- `Models.cs`, the document serialization in `WorkerClient.cs`, and
  `HistorySnapshot.cs` carry project settings. Check backend import/load/validate
  defaults as well as C# defaults.
- `backend/worker.py::finish_cut` prepares the visible curve mask separately from
  `ownershipMask`. `outlined_entries` applies the effective outline/feather.
- `backend/regions.py` supplies `rasterize` and `antialias_owned`.
  `backend/outline.py` supplies `adjusted_mask` and `settings_for`.
- `backend/region_editing.py::output_layer` applies saved source cleanup through a
  filtered source image. Export must account for this without replacing original
  source pixels in the retained crop.
- `backend/worker.py::export` currently creates PSD layers from already-cut RGBA
  images, preserves folders/order/visibility, saves a temporary file, reopens it,
  and atomically replaces the destination.
- The locally installed and pinned `psd-tools==1.19.0` exposes
  `PixelLayer.create_mask(image, top=..., left=...)`. Its implementation writes a
  user layer mask with a black outside background. Use this public API and verify
  serialized behavior before building the complete feature.

## Export algorithm

For every retained output entry, including an unlabeled remainder:

1. **Resolve the original source.** Follow `layerId` to the document source RGBA
   asset and source position. Sample the full original source, not `entry.image`,
   `outlineData.image`, a thumbnail, the merged document, or a cleanup-filtered
   temporary source. The source is the imported raster representation already
   stored in the project, including for imported groups.
2. **Resolve final visible coverage.** Use the same current, prepared Bézier
   coverage as output rendering. Named entries use their matched saved source
   curves; explicit part edits use their saved part curves; merged entries retain
   all contour groups; islands use their own geometry; unlabeled uses its final
   remainder outline. Preserve hole/fill-group semantics and the existing
   supersampled edge handling. Reuse a valid prepared mask or rebuild through the
   existing curve-rendering path. Never retrace a binary ownership mask for export
   or derive mask coverage from an already-multiplied cut alpha.
3. **Apply existing appearance settings.** Retain effective output outline and
   feather, including per-cut overrides, using `settings_for` / `adjusted_mask`.
   The unlabeled remainder keeps its existing zero outline/feather behavior.
   With both settings zero, coverage comes directly from the existing Bézier
   rendering path. This preserves the outlined export's appearance.
4. **Preserve cleanup.** Set mask coverage to zero at source pixels rejected by
   the saved cleanup decision. Current filtered sources remove their alpha;
   the new representation must express that removal in the mask while retaining
   original source RGBA underneath. Use saved rejection data rather than
   recalculating acquisition during export. Removed output entries remain omitted.
5. **Find and pad the crop.** Let `M` be the final 8-bit mask in source-local
   coordinates and `B = bbox(M > 0)`, with exclusive right/bottom bounds. Include
   all nonzero antialiasing and feather coverage, even where source alpha is zero.
   For ring `r`, source width `W`, and height `H`:

   ```text
   C = (max(0, B.left-r), max(0, B.top-r),
        min(W, B.right+r), min(H, B.bottom+r))
   ```

   A region with a 100 × 80 mask box and ring 100 keeps a 300 × 280 crop when
   source bounds permit. Validate that an exported Ready entry has nonempty
   coverage and visible pixels; fail with its name if the prepared state is
   inconsistent. Do not silently drop an expected layer.
6. **Create the pixel layer.** Copy `source.crop(C)` without resizing or changing
   RGB or intrinsic source alpha. Set PSD position to
   `(source.left + C.left, source.top + C.top)`. Preserve source-relative placement
   even for sources partly outside the document; the document canvas clips the
   composite. Do not trim the padded crop again by visible alpha.
7. **Attach the pixel mask.** Crop `M` by exactly `C` and pass the grayscale image
   to `create_mask` with the same document-space left/top. Use an enabled,
   non-inverted mask with black outside coverage, full density, and no additional
   Photoshop feather. Verify mask/layer linking so moving the layer carries its
   mask. Fractional coverage is already encoded in the grayscale samples.
8. **Preserve structure and save.** Keep output names, folder hierarchy, order,
   and visibility. Write one PSD through the existing temporary-file and atomic
   replacement flow, expanding verification to cover masks and retained pixels.

The intended alpha relationship is:

```text
pixel-layer alpha = original source alpha within C
PSD mask          = final curve coverage, with outline/feather and cleanup
visible alpha     = source alpha × PSD mask / 255
```

Match the existing pipeline's integer rounding. Applying coverage to both pixel
alpha and the PSD mask would darken soft edges and must be prevented. Masked and
baked exports should display equivalently; only masked export retains editable
hidden source content. Mask ring must not affect visible alpha or preview shape.

## Bounding box versus Chebyshev padding

The bounding-box method requires a bounds scan and rectangular copy, avoiding a
per-region dilation. It retains corner pixels farther from the region than `r`,
which is intentional. PSD pixel planes remain rectangular either way. Actual
speed and file-size differences need measurement: additional retained pixels can
increase compression, memory, and composite costs.

Defer a Chebyshev option until measurements justify it. If added, its retained
support must be the region **plus** its dilation by a square of radius `r`
(`2r+1` kernel), not a hollow ring that discards the region interior. A separable
maximum filter is a candidate. It would use the same visible Bézier mask and
still need a rectangular PSD crop, with intrinsic pixel support restricted outside
the dilated area. No crop-method selector is needed in the first release.

## Invariants and performance

- Export padding is separate from acquisition Region outline and output
  Outline/Feather. It must never change their geometry or radius.
- Preserve full independent named-region outlines and overlaps. Sibling evidence,
  nearby outlines, and exclusive ownership must not shrink a named export mask.
  Only the unlabeled remainder yields to named outlines, as in current rendering.
- Original sources, raw SAM masks, ownership masks, saved curves, and prepared
  project outputs remain immutable during export. Work on an export snapshot.
- Decode each original source once per export source group, reuse prepared mask
  assets, and crop before allocating PSD channel data. Avoid a new full-document
  mask allocation per cut. Keep transient arrays bounded; PSD channel storage may
  still accumulate until save.
- Initially prepare crops on demand. If an export cache is later needed, key it by
  original source content/position, final coverage and cleanup, effective
  outline/feather, ring, method, and renderer version. Ring changes must not
  invalidate acquisition or cut caches.
- Keep progress and cancellation. Clean up temporary files after failure; also
  cover worker termination, whose current cancellation path can bypass `finally`.
  A failed or cancelled export must preserve an existing destination.

## Implementation sequence

1. Add a focused PSD round-trip fixture: offset RGBA crop plus soft grayscale
   mask. Verify original RGBA, mask bytes/bounds/flags, composite, and editable
   behavior after reopening. Confirm Photoshop compatibility and movement linking
   before relying on the writer for production exports.
2. Add the document fields, defaults, backend validation, and undo/save/load
   coverage. Add and localize the Export settings popup and help icons.
3. Extract a small export-preparation helper, preferably in
   `backend/psd_export.py`, returning original crop, mask crop, and position.
   Share existing coverage preparation, including cleanup, instead of duplicating
   curve-to-cut logic. Dispatch masked versus baked writing at the final export
   layer-construction stage for both worker export operations.
4. Extend serialized PSD verification and export regression tests. Keep the
   disabled checkbox path compatible with existing baked exports.
5. Exercise UI controls and Photoshop editing, then measure representative export
   time, peak memory, and file size. Update user documentation and export tooltip
   wording to describe the implemented behavior.

## Acceptance checks

- Settings: default checked; ring defaults to 100 and is enabled only when checked;
  values below 100 rejected; false and valid ring values preserved; missing legacy
  rings default to 100 and saved rings below 100 normalize to 100; validation, localization,
  accessibility, narrow-window placement, save/load, and undo/redo exercised.
- Fidelity: reopened PSD raw RGBA equals the original source crop, mask data
  equals the expected coverage crop, and masked rendering matches baked output.
  Cover semitransparent pixels and soft edges to detect double multiplication.
- Editing: disabling the mask reveals padded source artwork; painting white into
  the padding reveals retained pixels; painting black hides pixels. Moving a layer
  keeps its mask aligned. Reopen the edited file in Photoshop.
- Geometry: cover holes, multiple contours, islands, merged parts, edited handles,
  named overlap, unlabeled remainders, nonzero outline/feather, per-cut overrides,
  cleanup-rejected pixels, and intentionally removed entries.
- Bounds: cover minimum ring 100, ring larger than the source, all four source edges,
  fractional curves, nonzero/negative source positions, transparent padding,
  and sparse regions spanning a large source. Ring changes must leave the
  document-space visible composite unchanged.
- Structure and failures: preserve groups, names, order, visibility, one-file
  export, stale-output guards, portable operation without the original PSD,
  project immutability, and destination preservation on writer/verification failure
  or cancellation. Never silently fall back to baked export when masking is on.
- Performance: compare baked and masked exports at rings 100, 200, and 400 on a
  representative dense and sparse project. Separate crop/mask work from PSD
  compression and merged-composite generation; the existing
  [export performance audit](export-performance-audit.md) identifies save-time
  compositing as a cost that bounding-box cropping alone may not resolve.
