# Outline and feather: outlined PSD export

The striped **Region acquisition settings** icon beside **Layers** opens a compact
menu containing **Outlined preview**, **Outline (px)** and **Feather (px)**.
Both accept decimal numbers from 0 to 256 in original source-image pixels;
zoom does not change their meaning. New projects default to **2 px outline** and
**1 px feather**. Existing projects retain their saved values; older projects
without these settings retain zero outline and feather.

The same menu keeps the Preferences-backed **Region outline (px)** available next
to these project output settings; it defaults to **6 px** and remains available in
Preferences. **Artifacts < (px)** defaults to **100**. During region acquisition,
detached selection islands smaller than 100 source pixels are removed before
region tracing and outlining. Their pixels yield to the unlabeled remainder.
Global output cleanup also removes a layer only when its largest connected alpha
island has fewer than 100 source pixels. This measures area, not width or bounding-box size;
diagonal neighbors connect and any nonzero source alpha counts. Many tiny islands
can qualify even when their combined area is large. A layer with an island at or
above the threshold keeps every pixel, including its small detached details.

Set the value to **0** to disable cleanup. Values are whole numbers from 0 to 1,000,000.
Click the **Output** canvas after changing it: classification runs on final separated masks
after ownership subtraction, before rendering, outline, or feather. It applies to
both named cuts and unlabeled remainders, and PSD export omit removed layers.
The setting is global even when an outline override is selected. The status and
Layers summary report removed layers; processing also reports removed pixels.
Original sources and raw SAM masks remain in the project. Lower the threshold and
click the Output canvas to restore cuts using cached masks. The value is saved and supports undo/redo.
With cleanup enabled, complete coverage is checked before intentional filtering;
removed pixels are counted separately and output no longer claims exact source coverage.

Before exclusive ownership, a near-identical anatomical parent/child pair (for
example, an `arm` selection that is at least 90% equivalent to `forearm`) is
combined into the more specific cut. Its full union is retained there instead of
leaving a thin parent-shaped rim. The application log records both the detailed
overlap decision and aggregate counts/pixels; the losing raw mask remains stored
as a Shared result and is restored if the competing prompt is removed.

**Outlined preview** is enabled by default to show the expanded, feathered version in **Output**
without exporting a PSD. It uses exactly the same original-pixel rendering as the
exported PSD. Edits remain pending while typing. Click the Output canvas to apply them;
progress and cancellation appear in the status bar. The last built output stays
visible until the replacement succeeds, and export waits for the pending changes. Layer thumbnails, isolation, visibility,
selection bounds, and **Preview selection mask** follow the outlined version.
Uncheck the toggle to compare with the normal separated output. The original
source and separated project remain intact. After prompt or region edits, return to **Output** to rebuild automatically.
Click the canvas to retry a failed or cancelled update.

Every normal output layer is already shaped by a 4x-supersampled, bicubically
reduced raster of its final Bezier region. The outlined preview starts from that
same coverage, so zero outline and feather matches normal output. Binary cut
ownership remains a separate saved mask used for coverage checks and rebuilds.
Source RGB is unchanged and output alpha never exceeds source alpha. The Regions
overlay displays each part's contours and transferred cubic spans.

Entering **Output** calculates the outline data before reporting completion, even
with preview off. These prepared assets are included in the portable project
and reused immediately by preview and export when their settings still match.
Changing settings invalidates the corresponding prepared data; a canvas click
refreshes it without another SAM inference. SHA-256 hashes compare each source
and its regions, prompts, separation settings, and cleanup threshold. An edited
source rebuilds its cuts together because their ownership can affect neighbors.
Unchanged sources reuse their masks, boundaries, cut images, and outlines.
Within an affected source, per-cut pixel hashes also reuse unchanged rendered
images and masks after ownership is recalculated.
Separate outline hashes include mask pixels, curve geometry, original pixels,
position, and effective outline/feather values, so per-cut overrides affect only
that cut. Global changes rebuild outlines whose effective settings changed.
Hashes and prepared assets survive portable project save/reload.

The fields normally edit defaults for all parts without overrides. To tune one
part, select it in **Output**, enable **Override selected cut**, and edit its
values. Disable the override to restore the defaults. Global and per-part values
are saved in `.cuttr` projects and participate in undo/redo. Invalid values are
highlighted and prevent saving/exporting until corrected.

1. Opening **Output** detects any missing masks and finishes separation, giving each selected pixel
   one owner within its source layer. All remaining visible source pixels are
   collected into one **unlabeled** layer per marked source. Complete coverage is
   checked, and outline data is calculated. **Output** shows the exact cuts when
   **Outlined preview** is unchecked.
2. **Export PSD** writes one outlined layered PSD at the chosen path, for example
   `parts-outlined.psd`. It uses the prepared parts, recalculating any
   whose settings changed. Each final
   separated mask is expanded independently, then feathered. Pixels are sampled
   from the original source layer, including pixels assigned to neighboring
   parts in the first pass. The expanded parts are not separated again: their
   overlap is intentional.

Expansion uses Euclidean distance with partial coverage for fractional pixels.
Feather is a Gaussian blur radius applied after expansion, so its soft fringe
can extend beyond the outline distance. The original selection is then restored
at full coverage: feather only softens added edges and never thins an existing
cut or reduces its original alpha. This also protects faint one-pixel details.
The **unlabeled** remainder is copied exactly with no outline or feather.
Original RGB values are preserved and
mask opacity is multiplied by original alpha; transparent source areas stay
transparent. Layers retain their names, order, folders, visibility and canvas
coordinates; their crop bounds grow as needed within the original source layer.
No-mask and fully shared detections do not introduce new parts in the exported PSD.

Changing these values does not require another SAM run: export reuses prepared
data or rebuilds from the finished separation and original source pixels. Repeated exports do
not accumulate expansion or feather. Changing prompts or confidence still
requires rebuilding Output before export.

The save dialog chooses the first PSD path; the companion adds `-outlined` to
its stem. An existing companion file triggers an overwrite confirmation. Each
PSD is verified before replacing its destination. If the second stage fails,
the completed first PSD remains available and the error reports its path.

Tests: `tests/test_outline.py` covers original-pixel recovery, intentional
overlap, fractional radii, alpha bounds, repeated exports, portable settings,
cache reuse, and the outlined PSD’s serialized pixels/structure. WPF `--outline-test`
uses `artifacts/ui-outline/fixture.cuttr` to exercise the actual toolbar handlers
and the two-file worker export.

Verified on 9 September 2026: 102 Python regressions and 50 WPF output checks
passed. The app built with zero warnings or errors in `artifacts/build-output`.
The WPF checks cover automatic layer creation on entering Output, canvas-click
commits, no rebuild during typing, hash reuse, and PSD export. Incremental
regressions also verify reuse of an unchanged cut within an edited source layer,
portable hashes, and recovery of missing generated assets. The rendered minimum-size
toolbar is in `artifacts/ui-outline/toolbar.png`; UI results are in
`artifacts/ui-outline/report.json`.
