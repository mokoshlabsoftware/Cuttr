# Cuttr

In **Working layers**, imported artwork lives in the blue, read-only **Initial images** folder.
Select an image and choose **Divide…**. Name the masked part and the remainder,
for example **Head** and **Body**. Supply one mask for Head. Cuttr takes Body
from the pixels outside that mask and places the outputs in a branch folder.
The input stays available as their hidden source. Select any output to divide again.

Choose **Art edit** to correct an initial image with **Brush**, **Smudge**, or
**Restore**. Restore paints back the original pixels. Corrections update the
working layers derived from that image and save in the project.

Select **Edit outline** to adjust the piece's Bézier cut. Cut pieces rebuild from
their shared source pixels and editable curves. A layer with no saved outline
starts with one traced from its alpha. **Edit fill shape** adds an optional curve
initialized from the outline. Fill samples visible colors along the cut's Bézier
edges, including the edges of holes. The fill shape curve sets the area to paint.
In the **Fill shape** tab, **Cross blur (px)** softens the seams where colors from
different borders meet. Its radius ranges from 0 (off) to 128 source pixels.
Choose a dependent layer to mark an area for underpainting. The dependent layer
can continue sampling the original occluding material.

Use **Extract from reconstruction…** to make a detail from a specific reconstruction effect
into an editable layer. The [desktop and MCP guide](docs/extract-from-reconstruction.md)
walks through extracting the Goblin Girl's eyebrows.

For a common boundary, select an outline segment in **Curves** mode and choose
**Link edge**. Select the corresponding segment on the other layer and choose
**Join edges**. Moving a shared point or handle rebuilds both cuts. Each fill shape
keeps its own control points.

Use **All created regions** in Inspector to work with splitting regions. Open
**Edit curves** to draw a new region or edit vertices and handles. Changing SAM
settings or prompts leaves existing regions available. **Regions stale** marks
layers whose regions can be recalculated. **Divide…** can use a saved first-part region or an imported PNG mask.

The bottom bar shows **VRAM free / total** in GiB, refreshed every two seconds
even during SAM calculations. It reflects available GPU memory across apps,
including Photoshop and Cuttr. Amber indicates less than 1 GiB or 10% free.
Hover for GPU names and individual readings on systems with multiple NVIDIA
GPUs; the bar shows the first adapter. Unavailable readings are marked explicitly
and retried automatically.

## Start

Double-click **Run Cuttr** on the desktop to open the WPF app. If it has not
been built yet, the shortcut builds it first. Use **Build Cuttr** after changing
source files. The prepared Python environment and model files are already local.

All compiler output and generated artifacts stay outside the source checkout:

```text
C:\Projects\cuttr\build\dotnet\   build output and intermediate files
C:\Projects\cuttr\build\artifacts\ test reports, screenshots, and exports
```

The same shortcuts are available from a terminal:

```powershell
.\scripts\build-cuttr.ps1
.\scripts\run-cuttr.ps1
```

Set `CUTTR_BUILD_DIR` to use another build folder.

Requirements for another machine: Windows, .NET 8 SDK, Python 3.13 x64, an
NVIDIA CUDA GPU, and the SAM 3 model assets in `sam3/`. Run
`scripts/setup-python.ps1` to prepare Python. See
[Python setup](docs/python-environment.md).

## Create masks from an agent

This repository registers the local `cuttr` MCP server for Codex. After Python
setup, open a new session in the trusted project. Other stdio MCP clients can
launch the project's `.venv\Scripts\python.exe` with the absolute path to
`backend/mask_mcp.py` as its argument. SAM prompts use the same local GPU,
weights, and first-launch license acceptance as the desktop application.

Use `list_mask_layers` to find a layer ID in a PSD or saved Cuttr project.
For a flat image, omit the layer ID. Call `create_mask` with an absolute
source path, an existing output directory, and either a SAM text prompt or a
layer-sized grayscale selection PNG. For example:

```json
{
  "source_path": "D:/art/character.psd",
  "layer_id": "layer-0",
  "prompt": "hair",
  "processing": "bezier",
  "extension_px": 6,
  "output_dir": "D:/art/masks"
}
```

`raw` (default) writes binary evidence. `bezier` uses Cuttr's cleanup and
curve settings, extends each island independently, then traces and rasterizes
its Bezier boundary. Extension defaults to 6 px and accepts 0–64 px. Set it
to 0 for tracing alone. Each call writes a new layer-sized PNG and returns
its path and layer offset. An empty selection returns a black PNG with null bounds.

Use `snapshot_region` with the first part's SAM prompt to get a native-resolution
crop. Generate and inspect its final mask, then call `divide_layer` with
`source_path`, `layer_id`, `mask_path`, `output_dir`, `first_name` and
`remainder_name`. Pass the crop's canvas `bounds` as `mask_bounds`. To divide
a result again, use the returned project path and the chosen piece ID.

Divide keeps each named part in one editable layer, including disconnected
elements and their holes. Each surviving disconnected remainder element gets its
own directionally named layer and native Fill shape. To combine previously
separated sibling islands, call `merge_layer_islands` with their layer IDs and
the new layer name. The merged layer retains its shared outline edges.
Preferences → Regions controls the island area cutoff for each side.
Use `create_layer_folder` to organize working layers and `set_layer_fill_shape`
to build an underpaint curve.

Run `inspect_layer_split` on a saved division with `moving_layer_id` and
`retained_layer_id`. It returns a comparison PNG and counts native pixels
that lost or gained coverage at rest. Supply a document-space `pivot` and
`swing_degrees` to see the joint bend in both directions. Set `coverage_bounds`
to a rectangle inside the joint that should stay filled to measure exposed
pixels with the moving piece hidden and at each bend. Use `bounds` to zoom in
on the cut and its editable anchors. Both rectangles use exclusive right and
bottom edges.

**Layers → Eye division…** and the MCP command `divide_eyes` create six editable
parts in each of `EYE_L` and `EYE_R` from a registered eye map. Use **Help →
List editing commands** or the MCP `help` command for the operation list.
See the [eye map format and Goblin girl example](docs/eye-division.md).

**Layers → Face extract** runs the facial selections and skin reconstruction
as one package. The [Goblin girl recipe](example/fringemain/Face%20extract.cuttr-recipe.json)
contains the native masks for `HeadNew`. Open it in Layer recipe or pass its
path to the `face_extract` MCP tool as `recipe_path`. Offline Help and
**About → Prompt list** show the [complete prompt package](docs/face-extract.txt).

**Hair strand extraction** is available through the MCP command
`hair_strand_extraction`. Inspect the isolated hair and make a disposable count
infographic. Pass only the number of independently movable whole locks and
whether there is a fixed base to `start`. On each returned project and layer ID,
use `select` with a freshly reviewed frontmost-lock mask, then `fill` with a
reviewed mask of the hair underneath. The magenta guide shows the removed lock
in the previous generation's frame. Use `no_fill` for a completely free tip.
Cuttr samples nearby pixels into the editable fill shape. Use `inspect` on an
earlier generation to see that fill in isolation after completing the loop.
Each response includes a registration token and native canvas bounds. A cut
returns the IDs of all separated remainder elements. `list_mask_layers` reports
the movable or fixed role in `hair_motion`.

**Substrands.** Keep a visible main trunk from the root to the primary tip.
Detach small side strands with short cuts across their bases at visible forks.
Review each major lock and the retained base, including the fringe and hair behind
the ears. Trace each visible tip to its fork. Give the branch and stem a separate
editable cushion at their shared cut. Strand cushions carry local painted bands
across the seam. Joint and strand cushions default to 10 px of alpha-only edge
blur. Each blurred Fill shape renders at 90% of its editable size about its own center.
Verify each owner in isolation and the assembled hair at rest and through its swing.

## Try Bed Games

1. Choose **Try Bed Games**, or open `example/bed games.cuttr`.
2. Expand **Base > Head** and double-click **Hair** to isolate it. Use **Edit
   outline** to correct its cut by hand. Hair samples the Head layer, which
   samples the original Bed Games artwork.
3. Use **New folder** in Layers, or right-click a folder and choose **New
   subfolder**. Move layers or folders by dragging their rows.
4. Double-click the **Head** layer to isolate it. Choose **Edit fill shape** to
   see the inferred bald head beneath Hair. In **Verts**, click a square
   anchor to see its round tangent handles. **Edit outline** switches to the
   original cut. Use **Divide…** to make another pair of parts.
5. **Body** under **Base** is the result of subtracting the Head cut from
   the original artwork.

The original illustration is `example/bed games.png`.

Older projects with current cuts open with those pieces in Layers. Projects
with pending region edits open on their original layers with the editable regions.

## SAM 3 license

On first launch, Cuttr shows the complete Meta SAM License and requires explicit
acceptance before the application can be used. Acceptance is tied to the exact
license file, so changed terms are presented again. The installed license remains
available from **Help → About & licenses…** and at `licenses/SAM_LICENSE.txt`.

See [license acceptance and installer requirements](docs/license-acceptance-and-installer.md)
and the [commercial release checklist](docs/sam3-commercial-release.md). The
current third-party notice inventory is not yet complete enough for a commercial
release; see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

## Preferences

**File → Preferences…** controls the shared color palette and UI language. Dark/light presets, custom colors, and language switches update open windows immediately. Save & close keeps your choices; Cancel restores them. See [preferences and localization](docs/preferences-and-localization.md).

## Graph interaction

**Live prompt preview** is enabled in Nodes. Select a prompt list and place the
caret on a prompt line: after a short typing pause, the Inspector shows a 256px
draft mask on each connected source marked for cutting. Source nodes show the
candidate status. Editing remains available, and late results from earlier edits
are ignored. Disable the toggle to pause previews.

Drafts reuse original cached masks or the resident SAM image features. A first
model load takes longer than subsequent prompts on the same source. These drafts
show raw selections before separation and never replace final masks. The installed
SAM encoder still uses its native input resolution; the smaller preview avoids
full-resolution mask processing and output rendering. See [node previews](docs/node-previews.md).

- Every PSD layer has a protected source node. Source nodes cannot be deleted.
- Mark a source layer for cutting or connect a prompt list to mark it automatically.
- Add a blank prompt list, then use its **Load…** button to choose **Body parts**
  or **Head details** from the **Character parts** collection, or load your own list.
- Use one prompt per line. Blank lines and duplicate prompts are ignored.
- Drag a purple output socket to a green source input. Clicking the two sockets
  in sequence also connects them. One list can connect to multiple source layers.
- Drag node headers to move nodes. Collapse lists with the header button.
- Click a noodle and press Delete to detach it. Alt+click also detaches a noodle.
- Duplicate or delete prompt lists using their buttons. Ctrl+D duplicates the
  selected prompt list. Deleting a list also removes its connections.
- Wheel zooms at the pointer. Middle drag, Space+drag, or dragging empty space
  pans the graph. Text areas scroll normally; Ctrl+wheel zooms over a text area.
- Use **Arrange** and **Fit** to recover the graph after moving nodes.
- Undo/Redo restore graph edits. Text fields retain their normal text undo.

## Image and project interaction

### Separate alpha islands

Open the striped **Region acquisition settings** icon beside **Layers** to adjust
Outlined preview, Outline, Feather, per-cut overrides, artifact cleanup, and the
Preferences-backed region outline. **Artifacts < (px)** filters detached source
islands by area (default **100**) before the image reaches SAM, then applies the
same check to SAM selections before tracing and outlining. Rejected pixels are
marked with dashed outlines in the source region view and excluded from every cut, including the
unlabeled remainder. After overlap separation, output layers
whose largest 8-connected island is below the threshold (including tiny unlabeled
remainders) are removed from Output and the exported PSD. **Island alpha < (%)**
(default **4**) also drops source and selection islands whose average alpha is below
that percent of full opacity. Set either to **0** to disable it; lowering a setting
and processing restores cuts from retained masks. Settings persist in projects and
support undo/redo. Removed layers and pixels are reported. The coverage guarantees
below apply with cleanup disabled; output cleanup intentionally omits the reported
artifact pixels.

Enable **Cap holes** to fill fully enclosed gaps in each acquired selection before
Bezier tracing and ownership. Border-connected gaps stay open, original SAM masks
remain immutable, and overlapping named selections still use exclusive cut ownership.

The log records every pre-outline cleanup that removes anything, including the
source layer and prompt, each clump's pixel area and bounds, and the configured
thresholds. Its per-run summary separately reports clumps removed from working
selections before expansion and entire output layers removed after ownership.
Original SAM masks remain stored so lowering the threshold can restore the selection.

The adjacent **Bezier curve options** menu controls the global SAM input
resolution, curve resolution (fit tolerance), maximum fit span, and source-island
separation. Existing regions stay unchanged until recalculated. Edit Curves
exposes the same options for the selected region; **Make options global** is the
only action that replaces the document defaults.

Processing assigns every visible pixel in each source layer marked for cutting
to one exclusive ownership mask. Overlap is removed only from ownership; the
pixel remains assigned to another cut. Each visible output layer is then shaped
from the rasterized Source Bezier region, so full named outlines may overlap while
ownership stays exact and separately stored. After every active named Bezier
region has been rasterized, its union is subtracted from the source alpha. Only
that leftover becomes the **unlabeled** layer, and its own region outline is then
applied while yielding to the finished named outlines. When SAM finds no masks,
the whole visible source becomes unlabeled. Processing checks complete exclusive
ownership coverage before replacing the previous output.

Outline data is calculated automatically when opening **Output** and saved
with the project, ready for preview and PSD export. Feathering softens
added edges while retaining the original cut's pixels and alpha. The
**unlabeled** remainder stays unchanged in the outlined version.

Detection and separation now produce masks first. RGB cutouts are rendered only
after island splitting, overlap ownership, and pixel-preservation checks finish,
followed by the outline pass. SAM itself still receives RGB to recognize objects.

**Separate alpha islands** in the inspector is enabled by default. Open
**Output** to split substantial disconnected regions of a SAM selection into
independent cuts, including paired eyes or legs that SAM placed in one mask.
Small detached marks stay with a nearby island; equivalent island detections
are combined to avoid redundant cuts. Each cut keeps its source pixels and has
independent visibility, folder placement, and outline settings.

Names such as **eye · image left** describe canvas position. The inspector keeps
the original SAM prompt; anatomical left/right still needs review. Disable the
option and return to Output to keep prompt selections together. Both modes reuse
the original cached masks. See [island separation](docs/island-separation.md).

### Reusable prompt collections

Open **Nodes → Prompt collections…** (also available in the **File** menu).
In **Project lists**, select the lists to keep, name the collection, and choose
**Save collection…** to save a `.cuttr-prompts` file in any folder. A copy stays
in your local library. For a single list, select its node and use **Save to
collection…** in the inspector.

Use **Load collection…** to import a collection. Preview its prompts, select the
lists you want, and press **Add to canvas**. Connect the new nodes to source
layers, then open **Output**. Each insertion makes independent copies and can
be undone in one step. **Export collection…** shares an entire saved collection.
The built-in Character parts collection contains the body and head presets.
Library files live in `%LOCALAPPDATA%/Cuttr/prompt-collections`; portable collection
files contain names and prompt text only. Project files still retain all their
own prompt lists and connections independently.

### Window and layers

The upper-right toolbar has **Minimize**, **Maximize / Restore**, and **Close**
buttons. Close uses the normal unsaved-project prompt.

Drag the logo or empty space in the top toolbar to move the whole app window.
Double-click that area to maximize or restore. Windows handles the movement and
snap behavior; toolbar buttons and the image canvas keep their normal interactions.

The draggable **Layers** panel now follows TracerLab's layout and icons. Drag its
header to float it, dock at the left edge, or drop it over the inspector as an
additional tab. Eye/slashed-eye controls hide and show layers and folders; diamonds
isolate them. Use the folder button to organize source layers or output cuts.
[Layers panel guide](docs/layers-panel.md)

- Source, Nodes, and Output remain separate views of one project.
- Wheel zooms; drag the image to pan. Fit shows the document, and 1:1 uses actual pixels.
- Layer eye icons control visibility. They do not change which source layers
  are processed; use **Mark layer for cutting** for that.
- Source pixels are immutable. Plain raster layers retain their original decoded
  RGBA channels. Masks and effects on complex source layers are rasterized on import.
- Complex PSDs use a composited source preview, including groups, blending and
  clipping. Visibility changes rebuild that preview. Their original PSD is embedded
  in the project so this continues working after moving the source file.
- Prompt changes mark output as out of date. Export is enabled after processing
  succeeds, so the exported PSD corresponds to the current graph.
- Cancel stops the worker and preserves the previous output. The next operation
  restarts it. Saving and export replace the destination only after success.
- Projects embed their source images; moving the original PSD does not break them.
- Projects support up to 512 MiB of metadata and 8 GiB of total uncompressed
  archive contents. Saving checks these same limits before replacing an existing file.
- Opening a project verifies its images before publishing them. Failed loads and
  colliding filenames cannot replace images in the current project or undo history.
- Generated session files are kept under `%LOCALAPPDATA%/Cuttr/sessions` while
  the app runs. Closing the app removes its session after any save decision.

## Shortcuts

**Tools → Terminal** shows live processing logs, timings, and full errors, with
copy and full-session export. Logs persist under `%LOCALAPPDATA%/Cuttr/logs`.
See [Log terminal](docs/log-terminal.md).

| Shortcut | Action |
| --- | --- |
| Ctrl+O | Open PSD |
| Ctrl+Alt+O | Open project |
| Ctrl+S | Save project |
| Ctrl+Alt+S / Ctrl+Shift+S | Save project as |
| 1 / 2 / 3 | Source / Nodes / Output |
| F | Fit view |
| Ctrl+D | Duplicate selected prompt list |
| Delete | Delete selected prompt list or noodle |
| Ctrl+Z / Ctrl+Y | Undo / redo graph edits |
| Escape | Cancel processing or pending connection |

## SAM 3 behavior and memory

Inference is offline, using the local Transformers checkpoint, BF16, SDPA, one
source layer at a time, and cached image features. Prompt results are cached by
source identity/pixels/offset, prompt, threshold, SAM resolution, and processing version. Full-size
mask resizing runs on CPU. Tests on the RTX 3070 Laptop used approximately
2.12 GiB of PyTorch-reserved GPU memory; other apps and the driver use additional VRAM.

The split **Create all regions | Res** control selects a 336 (Draft), 672 (Fast),
1008 (Standard), 1344 (High), or 1680 (Ultra) SAM input. Changing it at runtime
reloads the local model with matching positional buffers and regenerates masks;
source and exported pixel dimensions remain unchanged. If the selected size does
not fit in available VRAM, Cuttr reports the operation error, preserves the
document, releases failed allocations, and remains available for a lower-resolution retry.

**Output automatically separates overlapping masks into unique cut layers.**
Within each source layer, every selected pixel belongs to exactly one output.
Contained details get priority over larger selections; anatomical relationships
help separate hand → forearm → arm, foot → leg, and facial features → face.
For custom prompts, measured containment and mask size guide separation. Equivalent
peer detections use confidence with a stable tie-break, independent of prompt order.
Broader layers retain their remaining pixels. Separate source layers never erase
one another, and all selected source pixels, including their original alpha, are kept.

The Layers panel marks modified cuts **Separated**. A selection whose pixels all
belong to other parts says **Pixels assigned to other parts** and creates no empty
PSD layer. The inspector reports how many overlapping pixels were removed.
Original SAM masks remain in saved projects: changing or removing prompts and
processing again recomputes ownership from those originals without cumulative erasure.
Existing projects gain separation the next time you open **Output**, reusing their masks.

SAM 3 can still confuse anatomical left/right or find no mask. Separation cannot
infer an unseen joint or create two distinct parts from identical detections.
Cuttr exposes confidence and no-mask results instead of inventing missing pixels.
Review cuts before rigging; use more specific prompts or lower the threshold when useful.
Masks are generated at the model's native resolution and resized to the source layer.
Use short body-part descriptions: SAM 3 accepts up to 32 text tokens, including
special tokens. Longer prompts produce a readable error and preserve the previous output.

This app exports raster cut layers. It does not export Live2D rigs, recreate occluded
anatomy, or preserve editable Photoshop text, vector effects, or adjustment layers.
The exporter supports the standard PSD dimension limit of 30,000 pixels per side.

## Validation

Build and check dependencies:

```powershell
dotnet build Cuttr.sln -c Release
.\.venv\Scripts\python.exe -m pip check
```

Fast regression tests and real-model lifecycle:

```powershell
.\.venv\Scripts\python.exe -m unittest discover -s tests -p 'test_*.py' -v
.\.venv\Scripts\python.exe tests/check_separation_example.py
.\.venv\Scripts\python.exe tests/test_lifecycle.py
```

Application lifecycle harness (opens the app and exercises its actual command paths):

```powershell
.\build\dotnet\bin\Cuttr.App\Release\net8.0-windows\Cuttr.App.exe --self-test
```

Reports, screenshots, and test exports are in `build\artifacts\`. The backend integration
checks original raster fidelity, all 53 actual SAM prompts, cut pixel preservation,
PSD group names/offsets/pixels, portable project reopening, prompt amendment,
cache reuse, and deletion of unused output. The WPF harness also tests the real
textbox and socket event handlers, protected nodes, mode switching, and zoom.

[TracerLab code reuse](docs/tracerlab-reuse.md)

[Implementation audit and fixes](docs/audit.md)
