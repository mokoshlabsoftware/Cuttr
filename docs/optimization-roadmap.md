# Optimization roadmap

Original assessment: 9 September 2026. Prioritize responsiveness after opening the example, then repeat processing. The original review below includes one isolated backend profile, not a measured WPF frame-time diagnosis.

The UI performance pass has now been implemented and tested. See
[UI implementation status and measurements](ui-performance-plan.md#implemented-and-validated-9-september-2026)
for the delivered changes, measured isolation/undo gains, validation and remaining
profiling-dependent work. SAM3 and backend processing changes are outside that pass.
The zoom follow-up also implements display detail levels for selection contours;
the bundled 1% zoom render capture fell from 151.8 ms to 8.4 ms. See the
[zoom measurements and limitations](ui-performance-plan.md#zoomed-out-selection-follow-up).

## Evidence and scope

- `example/example.cuttr` is 39.4 MiB compressed, with a 4,730 × 4,646 canvas, 5 source layers, 53 results and 46 output cuts. It opens in Nodes mode.
- Its manifest is only 47,673 bytes and contains **no source or output Bézier regions**. Manifest read plus Python JSON parsing took 0.7 ms. Large geometry and snapshot costs are therefore secondary for this original archive, but relevant after processing with the current implementation.
- Source layer dimensions imply 79.2 MiB of decoded RGBA pixels; output cuts imply another 189.0 MiB. These are pixel-buffer estimates, not measured total application memory. Masks, thumbnails, geometry and graphics resources add to them.
- One isolated `Engine.load()` profile using a fresh temporary session took **2.58 s**, including **1.16 s** in 102 PNG loads. It excluded worker startup, WPF decoding, layout and rendering. Filesystem cache was uncontrolled; treat this as a sample, not a cold-load baseline.
- The repository's existing region audit reports 181.87 s for processing with all 53 SAM requests reused, pixel verification, save and reload combined. It is not an isolated processing benchmark, but shows why cached SAM inference alone is insufficient as the long-term optimization strategy. See [region audit](bezier-regions.md).
- Opening `example.psd` has a different import path and starts without these output cuts. Baseline both entry points before attributing the user's exact delay.

## Delivery order

Estimates are engineering effort, including focused validation. Performance targets below are acceptance goals to validate on this machine, not promised speedups.

| Order | Work | Expected benefit | Effort |
| --- | --- | --- | --- |
| 0 | Establish UI and worker baselines | Identify the largest stalls and verify improvements | 0.5–1 day |
| 1 | Separate canvas imagery from animated overlays | Smoother selection, idle behavior, pan and zoom | 1–2 days |
| 2 | Asynchronous image preparation and bounded cache | Faster view switching and isolation; fewer UI freezes | 1–2 days |
| 3 | Incremental UI refresh and lightweight undo | Responsive typing, visibility toggles and editing | 2–3 days |
| 4 | Preserve region caches and add display detail levels | Smooth interaction after generating regions | 1–2 days |
| 5 | Incremental worker pipeline and preview scheduling | Faster repeated Process and prompt previews | 2–4 days |

### 0. Establish reproducible baselines

Add timing and allocation counters around `OpenPath`, `SetMode`, `UpdatePreview`, `SetImages`, `BuildContour`, `RefreshList`, `RefreshInspector`, `CaptureSnapshot`, and worker request encoding/decoding. Record Dispatcher delay, render time, cache misses, decoded bytes, working set and managed allocations. Check WPF rendering tier and actual CPU/GPU utilization before proposing a renderer replacement.

Exercise the original project, original PSD, and a processed geometry-rich project. Measure first and repeated opens; Source/Nodes/Output switches; selecting a cut and a folder; isolate on/off; pan/zoom; prompt typing; point dragging; and Process with unchanged versus changed prompts. Separate SAM loading, encoding and decoding from rasterization, separation, tracing, outlines and file I/O. Use repeated interaction samples for p50/p95 and record machine/build/DPI/window size.

Targets: warmed selection and mode changes below 100 ms p95; input response below 50 ms p95; pan/zoom targeting 60 fps with p95 frame time below 33 ms; no sustained CPU activity from hidden canvases; memory stabilizes across 20 view/isolation cycles. Set open/process latency budgets after stage timings exist.

### 1. Make canvas repaint proportional to what changed

**Evidence:** `ImageCanvas.cs:44` invalidates the entire canvas every 100 ms while a selection exists. `OnRender` at line 131 then submits all displayed images and overlays again. `BuildContour` at line 200 converts/copies full-resolution pixels and scans their boundaries inside rendering on its first use. Pan/zoom clears transformed contour copies. The timer checks loading and selection, but does not explicitly suspend for hidden or minimized views.

**Changes:**

- Use separate retained visuals for background, images, selection animation and editable regions. Animate only the selection overlay; keep scene content under a shared viewport transform.
- Prepare and freeze selection geometry outside `OnRender`, with revision checks to discard obsolete selections. Preserve existing alpha/luminance semantics.
- Suspend animation when hidden/minimized; resume when visible. Reuse checkerboard and drawing resources, refreshing them on appearance changes.
- Cull offscreen images and overlays. Consider per-source composited display caches only if profiling still shows costly output compositing; preserve stacking and visibility semantics.

**Acceptance:** selecting a large folder does not perform pixel scans in rendering; selection animation does not rebuild image drawing instructions; pan/zoom does not clone every contour; existing outline and viewport behavior checks pass.

### 2. Stop repeatedly decoding images on the UI thread

**Evidence:** `SetImages` synchronously decodes missing full-resolution files (`ImageCanvas.cs:68–95`) and immediately evicts everything outside the current selection/view. Output → Source → Output and isolate → unisolate can decode the same files again. `SetRegions` has a separate full-resolution alpha-image cache. Output thumbnail generation also opens cut images on the UI thread.

**Changes:**

- Introduce a shared, byte-budgeted image cache keyed by asset identity and decode size. Retain recently used images across view changes, using eviction rather than keeping every image forever.
- Decode on a bounded background queue and publish frozen bitmaps atomically. Cancel obsolete work and retain the current usable view until replacements are ready.
- Use reduced-resolution display images at fit zoom, selecting higher resolution as users zoom in. Exact pixels remain authoritative for export and mask processing; exact selection geometry must not be derived from a reduced-resolution display image.
- Generate small output thumbnails once and load only realized rows. Share source bitmaps with region alpha rendering where compatible.

**Acceptance:** repeated view/isolation changes hit cache within the configured budget; no UI-thread file decoding; crisp 1:1 display and correct cut offsets; corrupt-load behavior continues to preserve the current project.

### 3. Reduce UI rebuilds and document-wide work per edit

**Evidence:** `OpenPath` calls `SetMode`, which already refreshes the preview/list/inspector, and then repeats those refreshes (`MainWindow.cs:200–226`). `RefreshList` clears and recreates row controls and menus (`MainWindow.Layers.cs:60`). Prompt text changes trigger `MarkEdited` plus list and inspector refreshes. `MarkEdited` serializes and Brotli-compresses the entire document synchronously (`MainWindow.RegionHistory.cs:26`). Compression bounds storage, but still traverses all geometry on every snapshot.

**Changes:**

- Coalesce refreshes into one update per state change. Split selection, visibility, text, geometry and processing invalidation so each updates only affected controls.
- Bind stable row view models to a recycling virtualized list. Add dictionaries for ID lookups; preserve selected items, scroll position, drag/drop and localization.
- Replace routine full-document snapshots with edit commands/deltas, grouping typing and drag gestures. Keep immutable processing outputs referenced by history, with explicit asset lifetime tracking. Retain full checkpoints for large transactional replacements.
- Replace repeatedly serialized outline readiness keys with dependency revisions; avoid cloning whole geometry-rich cuts just to change their display image fields.
- Parse worker responses and serialize immutable request data away from the Dispatcher. An `async` method currently still executes these synchronous operations on its captured UI context (`WorkerClient.Send`).

**Acceptance:** typing and visibility changes do not rebuild unrelated controls or serialize all geometry; each logical gesture remains undoable; save/export and old output references remain correct.

### 4. Scale region display without reducing authored accuracy

**Evidence:** `SetRegions` clears all fill and boundary caches on every call (`ImageCanvas.Regions.cs:27–37`), including ordinary preview/selection refreshes. Moving one vertex clears all line geometry. Rendering visits all displayed regions; clicking sorts regions and runs geometric containment checks. This becomes relevant after region generation, not for the untouched bundled project.

**Changes:** cache by region ID plus revision; invalidate only edited geometry; separate selection styling from geometry. Add cached bounds for culling and hit-test candidate filtering. Build display-only detail levels using screen-space error, preserving authored curves, alpha boundaries and provenance for processing/export. Cache alpha clipping resources and use full detail for active editing.

**Acceptance:** selecting a region does not rebuild unrelated paths; dragging one point updates only its region; holes, shared boundaries, handles and exported pixels retain existing behavior.

### 5. Reuse downstream processing, not only SAM masks

**Evidence:** `worker.py:636–784` reuses SAM masks but still rasterizes source regions, separates ownership, renders cuts, traces part boundaries, transfers spans and prepares outlines. The preview loop visits connected sources sequentially while `vision_for` retains features for only one source. A shared prompt across four sources can repeatedly replace those features. Stale preview results are already discarded, but an in-flight preview still occupies the same worker gate as explicit operations.

**Changes:**

- Add stage caches with dependency keys: source fingerprint, prompt/raw mask, region revision, competing prompt set, island/artifact settings, outline settings and algorithm version.
- Recompute ownership for the affected source when its prompt set changes; preserve other sources. A truly unchanged Process should reuse final cuts, geometry and outlines. An outline-only edit should reuse separation and raw cuts.
- Reuse source alpha/mask arrays within a bounded per-source pipeline; reduce PNG encode/decode round trips. Profile boundary tracing and span transfer before choosing compiled/vectorized replacements.
- Send compact operation-specific preview requests. Prioritize explicit actions over queued previews and coalesce superseded requests. Keep the current model resident; consider a byte-budgeted multi-source feature cache only after measuring VRAM headroom.
- Optimize archive verification with bounded concurrency or reduced duplicate file operations only if startup profiling warrants it. Preserve full validation and atomic publication.

**Acceptance:** unchanged processing reports reuse at every applicable stage; one-source changes leave unrelated output asset identities intact; stale previews do not accumulate; exclusive pixel coverage, artifact accounting, authored geometry, cancellation and portable save/reload remain correct.

## First implementation slice

Start with instrumentation, the separate selection overlay, asynchronous contour preparation, image-cache reuse, and removal of duplicate open/mode refreshes. These directly address ordinary interaction with the bundled example. Re-measure before moving into geometry or model changes. A GPU renderer rewrite or model quantization needs evidence beyond the current findings.
