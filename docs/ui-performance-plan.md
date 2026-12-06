# Normal-use UI performance plan

Scope: Source, Nodes and Output navigation, pan/zoom, selection, layer visibility,
typing and region editing. SAM3 integration, inference and model optimization are
outside this plan. Assessment: 9 September 2026, current working tree.

The reported roughly one update every two seconds is the problem to reproduce.
The original findings below informed the implementation. The broader
`optimization-roadmap.md` remains background material.

## Implemented and validated, 9 September 2026

The UI performance pass is implemented. SAM3 inference and integration were not
changed. The tested Release build is in `artifacts/ui-optimized/`; the normal
launcher builds the same source after the running application is closed.

- Graph viewport events update zoom/title state without general control refresh.
  Duplicate open refreshes and redundant identical scene requests are removed.
- Image content is retained independently of selection and region visuals.
  Marching ants update only their own drawing visual. Isolated views omit the
  outline; hidden and minimized views stop the selection timer. Theme-aware
  checkerboard resources are cached.
- Full-resolution images and thumbnails decode off the dispatcher through a
  shared 384 MiB reuse cache with two decoders. Active scenes retain their own
  references outside that reuse budget. Superseded scenes stop queuing further
  decode batches; complete replacement scenes publish atomically.
- Exact selection contours are prepared in background jobs, with revision guards,
  bounded concurrency and reuse tied to bitmap lifetime. Contours retain the
  existing fully-opaque alpha/luminance semantics.
- Layer rows are reconciled and reused when unchanged; only realized thumbnails
  request image data. Folder menus resolve current destinations when opened.
  Prompt typing no longer rebuilds the list/inspector on every character, and
  adjacent keystrokes are grouped in undo history.
- Undo checkpoints share immutable compressed geometry; edits invalidate only
  the affected region. Metadata remains checkpoint-based. Region refreshes keep
  unchanged geometry caches, point edits invalidate their region only, and region
  rendering skips offscreen layer bounds.
- Outline dependency hashes are reused while their exact input tuples match.
  Prepared display variants share read-only geometry. Worker request encoding
  and process startup run off the dispatcher; stale UI image results are ignored.

### Measurements

Release build, this machine, WPF rendering tier 2. The bundled project is used
for navigation, with live inference previews disabled. Timing samples measure
handlers and dispatcher draining, **not presented FPS or input-to-photon latency**.
The original two-second stall has not been reproduced directly in these fixtures.

| Workload | Before | After |
| --- | --- | --- |
| 20 warmed isolation toggles, handler p95 | 450.1 ms | 2.3 ms |
| 30 graph pan events, general control refreshes | 30 | 0 |
| Selected idle canvas, about 650 ms | 6 whole-canvas renders | 0 whole-canvas renders; overlay only |
| Isolated idle canvas after settling | Animation disabled in the preceding change | 0 image or selection redraws |
| 24,000-vertex metadata checkpoint, median of 10 | 109.9 ms using the original full serialization/compression algorithm | 2.8 ms with shared geometry |

The dense checkpoint comparison runs both algorithms on the same synthetic
document in one process. Navigation baseline is saved in
`artifacts/ui-performance/baseline.json`; current measurements and assertions
are in `artifacts/ui-performance/report.json`. The image cache remains within
its configured reuse budget; this does not claim a cap on total process memory.

Validation: performance (12 assertions), outlines/Output (50), region editing
(24), layer prompts (48), node actions (14), preferences/localization (70),
background calculation interaction (20), and cached node preview UI (13) passed.
The performance harness rejects unhandled UI errors and checks failed/superseded
image publication, row reuse, hidden/isolation animation, and immutable undo
geometry. Source and preferences captures were also rendered for inspection.

### Zoomed-out selection follow-up

The zoom sweep confirmed a substantial selection rendering cost: full source
pixel contours remained expensive even when the artwork occupied only a few
screen pixels. Selection contours now use cached display detail levels below
25% source-to-device-pixel scale. Each pooled cell spans at most one device
pixel; exact contours return at working zooms. Pooling uses the original opaque
alpha/luminance predicate and retains tiny islands, although subpixel holes can
merge in the overview. Source masks, authored geometry and exports are unchanged.
Offscreen selections are culled. Background generation rejects superseded zoom
levels, and a zoom-out skips the old dense path while its replacement prepares.
Isolation omits the redundant selection outline, as described in the follow-up below.

Bundled project, five selected source layers, animation and region overlays off:

| Zoom | Before, median capture | After, median capture |
| --- | --- | --- |
| 50% | 215.6 ms | 236.2 ms |
| 14% | 157.7 ms | 56.2 ms |
| 5% | 139.6 ms | 25.9 ms |
| 1% | 151.8 ms | 8.4 ms |

These are five-sample pan/dispatcher/software-render captures, **not live FPS**.
The unchanged exact-detail case at 50% shows run-to-run variation and remains
expensive; this follow-up addresses overview rendering. Baseline and current
results are `artifacts/zoom-performance/baseline.json` and `report.json`.
The six zoom checks cover holes, tiny edge islands, luminance semantics, exact
pixel edges, rapid zoom changes and unchanged source silhouettes. The existing
UI performance (12) and outline (50) checks also passed during this follow-up.
Run `artifacts/ui-optimized/Cuttr.App.exe --zoom-performance-test` to repeat.

### Selection streaks and animation follow-up, 10 September 2026

Selection rendering now rasterizes the cached horizontal/vertical boundary runs
into a device-pixel mask, clipped to the viewport. WPF composites the moving
texture through that mask instead of tessellating thousands of textured strokes
at large zoom coordinates. The bitmap is cropped to the occupied pixels so
overview selections do not require full-viewport opacity compositing. Pan, zoom,
resize, DPI changes and new contours invalidate the mask; animation reuses it.
The fully opaque alpha/luminance predicate and pooled overview detail are retained.

Isolation omits marching ants entirely because the isolated content already makes
the selection unambiguous. Hidden/minimized canvases also stop the timer, and
animation redraws only the selection visual in normal, non-isolated views.

Run `dotnet run --project tests/SelectionRendering -c Release` for pixel checks at
0.5%, 14%, 50%, 100%, 200%, 800% and 3200% zoom with 100%, 125%, 150% and 200% DPI.
These cover continuous one-pixel edges, animation coverage and mask reuse, holes,
islands, fractional pan and clearing the selection. The app's `--ui-performance-test`
also checks that isolation removes the overlay and its timer redraws. Offscreen
pixel checks do not reproduce the original graphics-driver streak directly; the
new path removes the complex stroke operation implicated by the earlier audit.

### Re-run the broader performance pass

Build with `dotnet build src/Cuttr.App/Cuttr.App.csproj -c Release`.
Run `.\build\dotnet\bin\Cuttr.App\Release\net8.0-windows\Cuttr.App.exe --ui-performance-test`. It uses the
bundled project and `build/artifacts/regions/fixture.cuttr`; regenerate the latter with
`.venv/Scripts/python.exe tests/create_region_fixture.py` if missing.
Set `CUTTR_UI_PROFILE=1` before normal launch to collect bounded timing samples;
closing that session writes `build/artifacts/ui-performance/session-<pid>.json`.

Follow-up candidates remain subject to larger-project traces: image-resolution
LOD/tiling, conversion to data-item recycling virtualization, more compact
metadata edit deltas, and display-only region simplification. They have not been
implemented in this pass. Pan/zoom still makes frozen screen-space contour copies
to preserve exact one-pixel strokes; a tested GeometryGroup alternative caused
expensive WPF path expansion and was removed. A real presented-frame trace of the
user's dense project is still needed before claiming the 60 fps goal across all
workloads. Backend processing optimizations remain outside this UI pass.

## Findings

| Interaction | Work currently performed | Location |
| --- | --- | --- |
| Nodes pan/zoom | Every `SaveView` raises `ViewChanged`, which calls `UpdateControls`. That refreshes multiple panels/states, queues previews and checks outline readiness. Graph pan completion also takes an undo snapshot and refreshes list/inspector. | `Controls/NodeCanvas.cs`: `SaveView`, `EndMouse`; `MainWindow.cs`: graph event subscriptions, `UpdateControls` |
| Selected image at rest or while panning | A 100 ms selection timer invalidates the whole canvas. `OnRender` resubmits every image, selection and region, and recreates drawing resources. | `Controls/ImageCanvas.cs`: constructor, `OnRender` |
| First selection of an image or folder | `BuildContour` copies full-resolution pixels and scans the whole mask inside `OnRender`. A folder can require this for multiple cuts. | `Controls/ImageCanvas.cs`: `DrawSelectionOutlines`, `BuildContour` |
| Source/Output switch, isolate, visibility change | `SetImages` synchronously decodes missing images and immediately removes images outside the new displayed/selected set. Returning to a previous view can decode them again. Region alpha images have a separate cache. | `Controls/ImageCanvas.cs`: `SetImages`, `LoadBitmap`; `Controls/ImageCanvas.Regions.cs`: `SetRegions` |
| Prompt/name typing or visibility edit | `MarkEdited` serializes and Brotli-compresses the entire document. Graph edits also clear/recreate the layers list and inspector. Cost grows with saved geometry. | `MainWindow.RegionHistory.cs`: `CaptureSnapshot`; `MainWindow.cs`: `MarkEdited`, graph `Edited`; `MainWindow.Layers.cs`: `RefreshList` |
| Region refresh or point drag | `SetRegions` clears all geometry caches, even when geometry is unchanged. Moving one point clears every region's boundary cache. | `Controls/ImageCanvas.Regions.cs`: `SetRegions`, `MoveRegionPoint` |
| Output panel refresh | Outline readiness repeatedly serializes/hashes the output dependency list; `QueueOutlinePreview` calls `UpdatePreview` whenever outlined Output is showing. | `MainWindow.OutlinePreview.cs`: `CurrentOutlineKey`, `QueueOutlinePreview` |
| Opening a document | `SetMode` refreshes preview/list/inspector; `OpenPath` explicitly repeats them immediately afterward. | `MainWindow.cs`: `OpenPath`, `SetMode` |

The two-second GPU monitor is worth including in a diagnostic A/B run because of
the reported cadence. Its process startup, query and parsing already run inside
`Task.Run`; the timer interval alone is not evidence that it blocks the UI.

## Implementation sequence

### 1. Capture the stall, then remove broad refreshes from gestures

Estimated effort: 0.5–1 day, including a baseline and the first small fixes.

- Add opt-in timings for input handlers, dispatcher queue delay, render callbacks,
  image decode, contour creation, panel refresh and snapshot compression. Record
  cache misses, allocations/GC pauses, working set and WPF rendering tier.
- Capture CPU stacks during an actual two-second stall. Separate UI-thread work,
  layout, WPF rendering/composition and disk activity. `OnRender` duration alone
  is not presented frame time; dispatcher callbacks alone do not measure FPS.
- Make graph viewport events update only transforms, viewport state and the zoom
  label. Update dirty/title state only on transition; exclude general
  `UpdateControls`, outline checks and preview scheduling from every mouse move.
- Preserve viewport persistence and any intended undo behavior, but commit once
  per gesture using a small viewport edit rather than a document-wide snapshot.
- Remove duplicate open/mode refreshes. Coalesce each logical state change into
  one appropriate refresh, with selection and visibility treated separately.
- Suspend selection animation when the canvas is invisible or the window is
  minimized. Temporarily disabling animation is a diagnostic comparison, not
  the final rendering design.

Gate: graph dragging invokes no general panel refresh or document serialization
per move. Compare the same interaction trace before and after this patch.

### 2. Separate the image scene from selection and region overlays

Estimated effort: 1–2 days.

- Retain separate visuals for background, image content, selection and regions.
  Selection animation changes only its overlay; unchanged image drawing
  instructions remain retained.
- Apply viewport transforms to retained scene content. Avoid cloning every
  contour during pan/zoom; preserve constant screen-pixel outline width and
  selection texture behavior explicitly.
- Prepare selection contours outside the UI/render callback using immutable
  inputs. Freeze geometry before publishing it; reject obsolete results with
  asset/selection revision checks. Keep input responsive while contours prepare.
- Reuse checkerboard, brushes and pens where valid; refresh appearance-dependent
  resources on theme changes. Cull offscreen images and region geometry.

Gate: zero pixel scans or file decoding inside rendering; selection animation
does not rebuild the image scene. Existing contour semantics, holes, offsets,
zoom anchoring and DPI behavior remain correct.

### 3. Keep image preparation off the UI thread and retain useful images

Estimated effort: 1–2 days.

- Introduce a shared cache keyed by asset revision and decode resolution, with
  a measured byte budget, eviction and bounded decode concurrency.
- Decode in the background and publish frozen bitmaps. Coalesce duplicate
  requests and discard stale completions. Keep the current usable view until
  the replacement scene is ready; do not mix images from different selections.
- Retain recently used Source/Output/isolation assets instead of evicting them
  immediately on each switch. Share compatible source/alpha bitmaps.
- Use display-resolution images at fit zoom and promote resolution as needed.
  Keep exact source pixels for export, processing and exact selection contours;
  a reduced display image must not change selection semantics.
- Load thumbnails asynchronously for realized rows and retain them in the
  bounded cache.

Gate: repeated view/isolation cycles reuse cached assets within budget, no decode
on the dispatcher, correct 1:1 pixels, and stable memory over repeated cycles.
Preserve atomic publication and existing corrupt/missing-image behavior.

### 4. Make typing and selection update only affected state

Estimated effort: 2–3 days.

- Keep stable layer row models and inspector controls. Update changed properties
  instead of clearing/recreating everything; use recycling virtualization with
  actual data items and deferred thumbnails.
- Use edit commands/deltas for text, visibility and geometry. Group typing and
  drag gestures; retain checkpoints for document replacement. Track asset
  lifetimes so undo keeps referenced output images alive.
- Cache outline readiness by dependency revisions instead of serializing/hashing
  the same list repeatedly during unrelated UI changes.
- Preserve per-region fill/boundary caches by geometry revision. Invalidate only
  the edited region. Add cached bounds for hit-test candidate filtering and
  viewport culling. Add display-only simplification only if measured complexity
  still requires it; authored curves and exported pixels remain authoritative.
- Avoid recreating localization bindings for unchanged labels during refreshes.

Gate: a keystroke or eye toggle does not compress the whole document or rebuild
unrelated panels. Selection preserves geometry caches, scroll position and focus.
Undo/redo, language/theme changes and region-edit behavior still pass.

## Reproduction and acceptance

Use Release builds on the same machine, DPI, window size and document. Keep live
SAM previews disabled and use already-prepared output for the baseline so normal
interaction is measured independently of inference. Test both the bundled
project and a representative geometry-rich project; do not regenerate regions
as part of every performance run.

Record idle behavior, ten-second pan/zoom gestures in all three views, selection
of individual cuts and folders, 20 Source/Output/isolation cycles, layer-list
scrolling, prompt typing, eye toggles, and point dragging. Distinguish first-use
decode/contour cost from warmed interactions. Test complex PSD visibility
separately: that path requests a faithful backend composite and is not simply a
local eye-icon update. If it dominates, coalesce requests and cache composites
by visibility state while preserving blending and clipping correctness.

Targets are acceptance goals, not promised speedups:

- Interactive frame intervals: target 60 fps (16.7 ms); initial p95 below 33 ms,
  with no repeated stalls above 100 ms during warmed pan/zoom or dragging.
- Input-to-visible-response p95 below 50 ms; warmed selection/view changes below
  100 ms. Report cold preparation separately and keep input responsive throughout.
- Hidden/minimized canvases perform no selection-animation work. Memory reaches
  a stable plateau within the cache budget across 20 navigation cycles.
- Validate viewport, outline, layers, node editing, region editing, undo/redo and
  localization behavior with focused existing harnesses plus interaction traces.
  Add performance regression coverage for costly real scenarios, not exact
  timing assertions that depend on transient machine load.

Re-measure after each slice and reorder remaining work by recorded stalls.
Expected initial implementation range is roughly 5–8 engineering days, subject
to profiling and geometry complexity. Investigate a renderer replacement only
if traces still show a rendering bottleneck after unnecessary work is removed.
