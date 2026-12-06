# Region implementation plan

1. Store editable, full-resolution cubic contours in layer coordinates, with stable region and vertex identities. Keep SAM evidence separate from edited geometry. Preserve holes and disconnected components.
2. Generate every connected prompt's regions, plus the source alpha outline, in one cancellable operation. Display translucent fills, curves, vertices and handles on the source canvas.
3. Allow one prompt connection per layer. The layer editor directly edits that node, including shared nodes. Offer explicit node creation when disconnected; migrate older multiple connections without losing prompts.
4. Rasterize cubic regions before ownership, clip against original alpha, and derive each output's boundaries after overlap/island separation. Distinguish inherited alpha boundaries from cut boundaries, with alpha winning ambiguous contacts.
5. Keep exact ownership masks separately, then rasterize every final cubic output region with supersampling and bicubic reduction. Use that coverage for both normal and outlined output; never resample source RGB or exceed source alpha.
6. Save geometry with the portable project; support undo/redo, stale-output detection, and source-coordinate placement in Output. Audit model validation, topology, editing, processing, persistence, and actual WPF rendering.

TracerLab reference: `GraphicCanvas` region overlays and screen-space topology,
`RegionBezierSegment` cubic geometry, and `RegionBezierRasterizer` supersampling
with bicubic reduction. Cuttr uses alpha-clipped SAM regions, rather than color
segmentation. The Python fitter is a separate bounded-error implementation.

## Implemented workflow

### Edit Curves tab

The Inspector keeps the attached prompt list and the **All created regions**
picker. The dedicated **Edit curves** tab contains geometry tools and the
selected region's Bezier options. Prompt regions and final ownership parts are
listed separately; split islands and the unlabeled remainder are available as
well. Selecting a part switches the Source overlay to ownership geometry. The
region picker and editing controls are available only in Source and Nodes.

Each row in **All created regions** has a trash button to delete that entire
region directly, including in Verts and Curves mode. The Delete key also removes
the selected region when the list has focus. Deletion updates the list and canvas
immediately and supports Undo. Every ownership region can be deleted.

The domain selector offers **Verts**, **Curves**, and **Regions / islands**.
Edit anchors and cubic handles directly on the canvas. Ctrl/Shift-click selects
multiple vertices or edges; keyboard deletion preserves at least three vertices
per loop. Linked edges must be detached before topology changes. The numbered
element list, bulk-action buttons, and numeric coordinate form have been removed
from Edit curves. The alpha silhouette continues to clip edits.

**Region fitting** now appears at the top of Edit curves. **Fit regions** runs
only the geometry stage for the selected source layer, restarting from cached
pre-fitting Bezier curves each time. It does not rerun SAM, cleanup, or mask
tracing, and it does not change the automatic-acquisition checkbox. See
[Region fitting](region-fitting.md) for controls and diagnostics.

Whole-region deletion is stored as a tombstone, so processing or reopening cannot
silently regenerate it. Process assigns deleted part pixels to the remainder;
if the remainder is deleted or edited, unassigned pixels merge into surviving
neighbors. Source RGBA coverage and exclusive ownership are checked after edits.
Undo/redo includes these operations.

**Bezier curve options** exposes SAM input resolution, curve resolution / fit
tolerance (0.1–8 px), maximum fit span (8–256 px), and island separation.
The toolbar menu edits document defaults. The matching Edit Curves panel starts
from the selected region's saved settings; **Make options global** explicitly
copies them to the document defaults. **Recalculate selected curves** normally
replaces only that region's geometry from its saved mask, preserves its identity,
marks output stale, and supports undo. Changing SAM resolution or island
separation reacquires only the selected source prompt, because those settings
change the evidence or its island topology. Raw SAM unions
remain immutable PNG assets referenced by `sourceRegions`; ownership baseline
masks are separate immutable assets referenced by `partRegions`. Both collections
and per-region fitting settings are portable project data. Manual regions receive a stored
mask on their first processing run. Legacy output geometry is migrated into
editable ownership regions when the project is loaded.

The dedicated `--region-editor-test` WPF harness writes its report and inspector
captures to `artifacts/region-editor`. Worker regressions are in
`tests/test_region_editing.py` and include offline refitting, fitting detail,
deletion persistence, immutable evidence, and complete exclusive coverage.

In Source, select a pixel layer and open its prompt compartment. Create its prompt
node if necessary, then add the prompts to that node. Create all regions builds
every requested SAM union and the source alpha outline in a cancellable operation.
Creating regions replaces that layer's old regions, including manual edits and
deletion tombstones, while reusing immutable SAM evidence when possible. The
triangle beside a prompt selects its existing region immediately or generates it
when absent.

With **Separate alpha islands** enabled, a prompt that finds disconnected substantial
matches creates separate editable source regions immediately, using the same
island rules as output processing. Paired matches have image-left/image-right
names in the inspector. Click either region on the artwork or select its inspector
row; repeated clicks on the prompt's triangle cycle through its regions. Holes
and small detached marks stay with their owning region. Edits, deletion, and
curve recalculation affect only the selected region, while the original shared
SAM mask remains available after save/reload. Unedited older combined regions
split when recreated; explicit recreation replaces existing manual edits.

Regions appear on the artwork. Alpha boundaries use the accent color (green in
the default theme); cut boundaries use the configurable Cut boundaries color
(red by default). Fills are translucent and clipped by the source alpha. Small
regions take precedence when selecting overlapping fills.

Enable Points, select a region, and drag an anchor or one of its two handles.
Right-click a cut curve and choose **Insert vertex here** to insert a vertex using de Casteljau subdivision, which
does not change the curve. Delete removes the selected anchors. In working layer
outlines, a loop with fewer than two surviving anchors disappears. Shared
junctions update on both sides. Each completed drag is one undo step. Escape cancels an active drag.
The source alpha silhouette itself remains authoritative and is not editable.
Closely packed markers are reduced at low zoom; zooming in reveals more points.

New region starts a closed cubic region: click for anchors, drag for tangent
handles, and press Enter or double-click after three points to finish. Escape
cancels. Its generated prompt name is added to the attached node and can be
renamed in the layer editor. Manual regions process without SAM inference.
Removing their prompt excludes them from processing, but keeps their geometry
visible and editable until explicitly deleted or replaced by recalculation.

### Stale calculations

SAM resolution, confidence threshold, region outline, hole capping, artifact threshold,
island alpha, fitting settings, and prompt changes never hide or discard saved regions. The layer list displays
**Regions stale**, and the inspector explains how to update them. Source and
ownership regions remain selectable and editable, including after save/reopen.
Output builds reuse existing source geometry and its original evidence without
changing its calculation metadata or caching old masks under new SAM settings.
Missing prompts can still be calculated when building Output.

**Cap holes** fills only fully enclosed gaps in each transient ownership
selection, and fills again after its region outline is applied for tracing.
Border-connected gaps remain open, stored SAM masks are never rewritten, and
named regions may still overlap before exclusive ownership.

Use **Recalculate all regions** to update every prompted source, **Create all
regions** for one layer, or **Recalculate selected curves** to refit a stored
mask. Merely selecting a prompt or opening Output keeps existing regions.

Process rasterizes cubic regions at 4x resolution and reduces coverage with a
bicubic filter before pixel ownership and island separation. Cut fitting allows
up to one pixel of sample error; simple polygons and tiny details preserve sharp
corners. Alpha contour runs retain their original raster coordinates. Ownership
is clipped to nonzero source alpha, and unlabeled output retains the remainder.

Each output carries its final contours plus exact subcurves from every source
region that borders it. This includes boundaries created by competing prompts:
an eye curve belongs to both the eye and its surrounding face. Transferred spans
retain source region/vertex IDs and parameter intervals. Interval membership is
sampled at quarter-pixel spacing; new alpha contacts use the final alpha contour
instead. Output geometry uses original layer coordinates, so crop offsets do not
move curves away from their part. Output displays the rendered artwork only: no
region curves, boundary lines, fills, points, handles, or geometry editing controls.
Region display, selection, and editing are available only in Source. Switching to
Output cancels an active source drag or unfinished region.

Normal PNG/PSD cuts take their visible shape from the saved Source Bezier region
raster, including its full region outline and exact handles. Ownership subtraction
does not retrace or trim named visible regions. An explicitly edited part uses its
own saved curves instead, and the unlabeled remainder uses its part outline.
The binary ownership mask remains separately stored for lossless accounting and
recalculation; named visible curve rasters may overlap across their full outlines.
Outlined preview and the companion outlined PSD build on the same supersampled
cubic coverage. The original source RGB is never resampled, alpha never exceeds
the source, and inherited alpha edges retain source opacity. Expansion/feather
remain additional settings on this prepared output.

Portable projects save geometry, provenance and raw SAM evidence. Saving after
region generation but before Process also preserves that evidence for offline
reuse after reload. Legacy projects with multiple prompt nodes on one layer merge
their prompts into one attached node during loading, retaining reusable originals.
History snapshots are compressed and bounded to 128 MiB / 100 undo steps. Canvas
boundary paths are cached during zoom/pan. Geometry-rich manifests allow 128 MiB
and undergo finite-coordinate, identity, contour and transferred-span validation.

## Audit

Run `.venv/Scripts/python.exe -m unittest discover -s tests -p 'test_*.py'` for
worker regressions. `tests/create_region_fixture.py` creates the WPF fixture;
`Cuttr.App.exe --layer-prompts-test` writes `artifacts/regions/ui-report.json` and
Source/Output screenshots. `tests/check_regions_example.py` processes the real
example with cached SAM evidence, compares every owned output pixel to its source,
checks exclusive ownership coverage separately from visible curve rasters, and
verifies portable save/reload.

The WPF harness uses actual controls and shared gesture methods; it does not claim
an external physical mouse walkthrough. The original example assets remain intact;
the audited geometry project is written to `artifacts/regions/real.cuttr`.

Final validation (9 September 2026): 87 Python regressions, 28 region/prompt WPF
checks, and 44 existing prompt-collection WPF checks passed. The Release build
has zero warnings and errors. Source and isolated Output captures were inspected.
The real audit reused all 53 SAM requests, produced 51 source region records
(including five alpha outlines) and 60 output parts, and independently verified
all 7,308,592 visible source pixels exactly once. Portable reload matched the saved
document, including shared boundary provenance. This run took 181.87 seconds,
including processing, pixel verification, save and reload.

## Working layer anchors

Select an anchor or drag a marquee to select several. Drag the selection to move it. **Delete selected anchors** removes the selected points. **Merge two anchors** joins a selected pair. A contiguous run on one loop collapses to one anchor. Separate branches retain their incident curves at the shared position. **Merge area…** previews a radius in source pixels before joining the anchors inside it.

The canvas previews outline changes during a drag. When an edit ends, the renderer finds the old and new cubic spans and recalculates the affected 256 × 256 source-pixel tiles. It reuses the rest of the layer. Changes to a pixel source, expanded layer bounds, fills, reconstructions, and spatial effects can require a full render. Later edits supersede pending calculations.
