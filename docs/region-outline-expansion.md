# Region outline expansion before Bezier conversion

Selection regions grow by a configurable outline (default **6 px**) before they
are converted to Bezier curves. Each SAM selection receives its **full radius**
independently, including along shared boundaries and inside other selections.

## Behavior

- Open **File → Preferences… → Regions** and set **Region outline added before
  curve conversion (px)** — a whole number from 0 to 64, stored in
  `%LOCALAPPDATA%/Cuttr/preferences.json`. Default is **6**; **0** traces the
  exact selection.
- When regions are (re)built, each SAM selection gets Euclidean dilation by
  the configured radius, clamped only by the source canvas. Sibling evidence,
  shared boundaries, and other outlines never reduce this growth. Overlaps
  between selections and their outlines are intentional. A surviving 1 px strip
  with a 6 px outline becomes 13 px thick, even inside a larger selection.
- Artifact islands never get an outline: detached components smaller than
  **Artifacts < (px)** (default **100**) or whose average source alpha is below
  **Island alpha < (%)** (default **4**) drop out of the evidence before island
  splitting and expansion. Both checks also run on source islands before SAM.
  Rejected pixels are marked with dashed outlines and excluded from every output, including the
  unlabeled remainder. Neither kind of island blocks a sibling region's growth.
  Both settings live in the region acquisition popup; **0** disables each.
- Growth crosses the transparent source boundary: a 3 px outline on a silhouette
  edge reaches 3 px into the transparent background. Tracing expanded regions
  skips the alpha clip (`clip_alpha=False`); edge kinds still follow the real
  alpha, so the outer outline edge keeps the exact-footprint treatment of any
  transparency boundary. With **0**, geometry stays clipped to the exact
  silhouette as before.
- Regions keep the radius they were traced with (`outlineRadius`). Changing the
  preference marks layers **Regions stale** while retaining their visible,
  editable geometry. Output also keeps using the saved regions. Explicit
  **Recalculate all regions** rebuilds every prompted source layer from cached
  evidence when the SAM inputs still match; a new resolution or threshold uses
  its own inference cache.
- User-authored geometry is sacred: **edited**, **manual**, and **deleted**
  regions are never re-expanded or retraced by a preference change.
- **Recalculate** in the region inspector (refit) reapplies the full current
  radius directly to the stored evidence, independently of siblings.
- Successful layer creation and **Recalculate all regions** show the updated
  source selections on the currently displayed layer. They exit part inspection
  so unexpanded ownership boundaries cannot hide the new selection outlines.
  Parts remain available by selecting them again in the inspector.

## Scope decisions

- **Selection (source) regions expand** — including every split island, each
  receiving the full radius. Island identities come from original evidence for
  saved edits and deletion, but their outlines may overlap. Dilation distributes
  over union: outlining the islands independently produces exactly the same
  combined mask as outlining the raw prompt union before splitting. Splitting
  therefore cannot suppress thickness or carve shared borders into the outline.
- The **unlabeled remainder** is created only after every named outline is
  finished. Cuttr rasterizes the final named Bezier regions, unions them, and
  subtracts that union from source alpha. The remainder then receives the same
  region outline in a second step: it may grow into free transparent space, but
  never into a finished named outline. Unlabeled territory never blocks named
  regions.
- **Named part ownership** starts from the exact separated evidence so island
  identities remain stable. Each final Bezier outline then takes its additional
  source pixels only from the still-unlabeled pool. Named outlines may overlap
  visually, while their stored ownership masks remain mutually exclusive.
- The **alpha silhouette** region never expands — it is the boundary reference.
- Output outline/feather (toolbar **Outline/Feather**, outlined preview and PSD
  export) is unchanged and independent: it applies at render time, where
  expanded parts intentionally overlap.

## Implementation

- `backend/region_expand.py`
  - `outline_region(mask, radius)` — full Euclidean dilation of raw selection
    evidence. It takes no sibling mask. The distance transform runs within the
    evidence bounds padded by the radius, clipped only to the canvas.
  - `expand_regions(masks, radius)` — batch; one distance pass over the union
    assigns each free pixel within radius to all regions containing its nearest
    original pixel.
  - `expand_region(mask, others, radius)` — single region against the union of
    sibling originals. A free pixel joins when the nearest original belongs to
    this region, including an original shared with another prompt. The distance pass
    runs on a window padded by `2*radius+1` so nearby blockers decide
    ownership correctly. These collision helpers are not used for named source
    outlines. The unlabeled remainder uses `allow_shared_seeds=False` to keep
    yielding to finished named outlines.
- `backend/separation.py` — `remove_artifact_islands(pixels, alpha, minimum_area,
  minimum_alpha)` drops detached components below the artifact area or the mean
  source-alpha floor before island splitting; background is never counted as a
  dropped component.
- `backend/worker.py` — `process` / `create_regions` / `create_editable_regions`
  read `options.regionOutline` (default 0, validated 0–64) and thread it through
  `process_all`; each prompt expands independently from its own filtered SAM
  evidence, without constructing sibling blockers. The final named outlines are
  rasterized and unioned per layer before separation: their added pixels are
  assigned exclusively without merging raw islands, and `editable_parts`
  subtracts the same union to create the unlabeled remainder last. Normal Output
  builds preserve existing region geometry and metadata;
  explicit region creation applies new settings. New imports default to
  `artifactThreshold=100` and `minIslandAlpha=4`; legacy projects without an
  explicit threshold use the same 100-pixel default.
- `backend/region_editing.py` — `source_prompt_regions` filters artifact
  islands, applies the full outline to each surviving island, and stamps
  `outlineRadius`, filter settings, and fitting
  settings, plus a calculation-version stamp so current identical calculations
  retain stable region identities while legacy expansion geometry is retraced.
  Normal Output preserves existing regions; explicit recalculation
  retraces untouched regions even when settings match, so old suppressed
  outlines are recalculated. `refit_regions` re-filters and applies the same full
  dilation from stored masks. Remainder refit yields to finished named outlines.
- `backend/regions.py` — `validate_regions` accepts an optional finite
  `outlineRadius` from 0 to 64; `region_bounds` measures a region's bounding
  box over anchors and handles.
- The worker's `[region]` log line
  records `outline` (effective radius), `evidence` (island bbox before the
  outline), `grown` (mask bbox right after outline application, before
  tracing — exact pixel proof, free of curve-fitting tolerance and Bezier
  handle overshoot), `bounds` (traced geometry bbox), and `growth` (outward
  growth per side over fitted geometry). `evidencePixels` and `addedPixels`
  report the actual evidence area and new mask pixels. An unchanged bbox does **not** prove zero
  growth: local edges and holes can grow without moving an extremum. Fitted
  `bounds`/`growth` include Bezier handle overshoot, so `addedPixels` is the
  definitive measure of whether expansion added any pixels. The unlabeled remainder logs the same
  `evidence`/`grown` pair as `[region] <layer> / unlabeled`. The app's
  `Settings` line records the `region outline` preference next to the
  render-time outline/feather.
- The worker's `[artifact cleanup]` log line is emitted before region expansion
  whenever a selection changes. It records the layer/prompt, removed clump and
  selection-pixel counts, each clump's exact area and bounds (up to 20 entries),
  rejection reason, alpha, and active thresholds. Output metrics retain aggregate
  `preOutlineArtifactIslands` / `preOutlineArtifactPixels` counts, and the app log
  writes those separately from whole layers removed by the post-ownership pass.
  The raw SAM mask remains immutable; "deleted" means removed from the working
  selection and every output. `rejectedPixels` counts the rejection union; a
  read-only `isRejected` alpha diagnostic retains its exact mask and dashed contours.
- C# — `PreferenceData.RegionOutline` (default 6, clamped 0–64), Regions tab in
  `PreferencesWindow`, `regionOutline` sent on `process` / `create_*` /
  `refit_regions`, `BezierRegion.OutlineRadius` round-trips through projects
  and history. `Document.MinIslandAlpha` (default 4) and the artifact threshold
  edit in the acquisition popup; `BezierRegion.ArtifactThreshold` /
  `MinIslandAlpha` stamps round-trip so threshold changes retrace untouched
  regions. Stale regions stay on the Source canvas and in the inspector;
  freshness checks affect status labels only.

## Coverage guarantees

Exclusive pixel ownership begins with the **original** evidence, preserving raw
island identity and named-vs-named priority. Rasterized named Bezier outlines
then claim additional visible source pixels only where ownership is still empty.
Their union is therefore exactly what is removed before the unlabeled base is
created. Visible output masks rasterize the saved Source Bezier regions, including
their full overlapping outlines; ownership remains exclusive and separately
stored. The unlabeled remainder uses its own saved part outline. Single-prompt
requests use the same independent dilation as layer and document creation.
Expanded selections contain their original evidence plus every canvas pixel
within the outline radius. They can overlap siblings' evidence and outlines;
only the ownership assignment and the derived unlabeled remainder are exclusive.

## Testing

- `tests/test_region_expand.py` — full dilation tests (thin strips, exact and
  fractional radius, canvas edges, overlapping islands equivalent to outlining
  the raw union), plus collision helper tests for remainder behavior
  (exact radius, disjointness, boundary blocking, contested gaps, holes,
  overlapping originals sharing a halo, remainder priority, wide-window blocking,
  invalid input).
- `tests/test_region_outline.py` — engine-level: full growth into sibling pixels,
  1 px evidence inside a parent becomes 13 px thick at radius 6, zero keeps exact
  evidence, radius changes retrace from
  cached evidence without SAM, refit reapplies the current outline, invalid
  radii are rejected, overlapping evidence grows identically for layer creation,
  document recalculation and refit, artifact/faint islands drop out before the
  outline, ownership gains only formerly-unlabeled outline pixels, and the
  remainder is subtracted from finished named Beziers before its own outline.
- `tests/test_artifact_cleanup.py` — pre-outline island filtering semantics:
  pre-SAM filtering, dashed diagnostics, output exclusion, strict threshold boundary, legacy projects
  keep cleanup disabled, new imports default to 100 px and 4%.
- `MainWindow.PreferencesTest.cs` — preference round-trip, clamping, Regions
  tab validation, and Cancel restore.
- `MainWindow.LayerPromptsTest.cs` — layer and document-wide creation switch
  from an inspected ownership part to the calculated source selections.
