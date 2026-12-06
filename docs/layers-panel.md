# Layers panel

**Working layers → Creation** shows source layers before their cuts. Indentation
shows successive generations, and you can isolate a latent source directly.
**Working layers → Stack** shows the frontmost pieces at the top. Drag above or
below another piece to set the order used by the canvas, Output layers and PSD.
Pieces can cross branches while keeping their creation history and folder
membership. Each new split takes the source's place in the stack. For **Divide**,
choose whether the first part goes above or below the remainder.

PSD groups can hold consecutive pieces. If another piece sits between members
of an organizational folder, the PSD places those members at their individual
depths. Use **Keep folder together in stack** in the folder's context menu to
move it as one group. Folders with effects and imported PSD groups also move
as units. Use **Move to folder** to explicitly change membership.

The [Face extract package](face-extract.txt) is available from the Layers menu
and the draft recipe editor.

To replace the artwork behind an existing cut tree, select its root in
**Initial images** and choose **Inspector → Family → Reload source…**. Choose
the revised PNG with the artwork in the same position. If the dimensions differ,
Cuttr offers to scale it to the existing source frame. Dependent layers rebuild
from their saved cuts, Fill shapes, effects and paint. Embedded reconstruction
images remain their own pixel sources. Undo restores the previous artwork tree.

### Divide model into parts

Choose **Layers → Divide model into parts**. Add saved regions or PNG masks,
name each part, and order them from front to back. Overlapping selections give
the front part the visible pixels and extend the back part’s fill shape.
Unclaimed artwork becomes the named remainder. Each output owns an editable
outline shape and fill shape. Use **Add fill shape mask…** to extend an output.
Desktop PNGs use layer or canvas dimensions. The MCP command `divide_model`
also accepts crop bounds. The division creates one branch and one recipe step.

### Common area at a limb joint

Choose **Edge** in the layer Inspector and click the shared Outline shape segment.
Open **Common area**, set **Extrusion distance** and choose **Extrude face**.
The selected layer extends into its neighbor using the neighbor's source pixels.
Opacity fades linearly from 100% at the shared edge to 0% at the chosen distance.
Each edge starts at 30 document pixels and stores its own distance on the selected layer.
Set the distance to zero and choose **Extrude face** to remove that extrusion.
Any existing anchor settings on that edge then take effect again.

Select one or more stitched outline anchors, then open **Inspector → Common area**.
Check the edges where two pieces belong to the same limb or tail. For example,
at crossed feet, check the front foot’s connection to its own shin and leave
the contact with the other foot unchecked. Each edge lists its neighbor and
document coordinates so you can distinguish contacts on the same layer.
**Range** sets how many source pixels extend across the stitch. **Feather**
sets the width of the fade at its outer edge. Choose **Apply common area**.
Clearing the edge and applying restores exclusive coverage.

The notebook icon in the Layers toolbar opens the floating **Layer recipe** panel.
The tree connects named layers with curved lines. Select a step in a node to inspect
its split settings or effect parameters. The project keeps
the order of recorded divisions, merges and effect changes through saves and undo.
For older projects, Cuttr recovers the surviving operations from layer dependencies and effect stacks.

Choose **Export recipe…** to save a `.cuttr-recipe.json` file. In another project's
Working layers view, open **Layer recipe → Open recipe…**, inspect the steps and choose
**Apply to project**. Pick the destination layer. At each split, use the saved mask
scaled to the new layer, a saved region, or a replacement PNG. Cuttr connects later
steps to their matching outputs. Reconstruction effects can use an existing attachment
or a registered PNG supplied for the new artwork. Cancelling leaves the project intact,
and one Undo reverses a completed application.

Choose **New recipe** to start with a single source node, or **Edit a copy** to start
from the recorded tree. In **Draft recipe**, select a node and choose **Divide**.
Name both outputs, then select either output to divide it again. **Add effect** edits
the selected node's effect settings in the draft. Removing a split also removes its
dependent steps. **Undo draft edit** restores them. Switch between the project and draft
trees at any time. Export saves the draft to disk. **Apply to project** runs it as
one undoable edit and keeps the draft available for reuse. For a named split without
a saved mask, choose SAM 3 to locate the first part and inspect its native crop, or
supply a region or PNG. The remainder comes from the same mask.

Cuttr now uses a separate Layers panel based on TracerLab's panel chrome and icons.
The original eye/slashed-eye vector template, tab styling, diamond isolation glyphs,
R raster badge, folder and docking glyphs are reused. The drag completion and docking
rules are adapted from TracerLab's workspace-panel implementation.

The compact panel now starts at 165px (half the former 330px width). Layer actions
sit above the thumbnail and title, with smaller icons and fonts reduced by one.
Existing saved floating widths migrate to half their previous size once.

Each source pixel row also has a small closed-curve icon beside the eye and
isolation controls. It toggles that layer's saved alpha cutout Bézier overlay;
the highlighted state means enabled. This view setting is stored in the project
and supports undo without marking Output stale. It follows the Regions master
switch and source visibility, and leaves rejection diagnostics visible. Before
an alpha curve exists, the disabled icon explains how to create regions in its
tooltip. The alpha boundary remains read-only.

- **☰** in the panel toolbar opens a 280px prompt/tag compartment. Floating and
  docked panels expand to accommodate it; closing it restores the compact width.
- Select one source pixel layer. If it has no prompt node, **Create prompt node**
  creates and attaches one in either Source or Nodes view. Each layer accepts one
  prompt node, and you can create nodes for any number of source layers. Edit
  the multiline list with the pencil (one prompt per line) and leave the field to apply it.
  Layers show separate prompt buttons by default; click one to select its saved
  region or create a missing one. The source inspector keeps its multiline editor.
  **Load…** and **Save…** below the list reuse prompts from files or the library.
  Shared nodes update every connected source, without detaching or cloning.
- Switching between Source and Nodes retains the selected layer and the same
  prompt and region inspector controls, including **Create all regions**.
  Selecting a source node also selects its layer; selecting a layer restores its
  inspector after inspecting a prompt node.
- The split **Create all regions | Res** control builds the alpha outline and
  every connected prompt's regions only when the layer has a connected node with at least one non-empty
  prompt. The button stays disabled for disconnected, empty, or whitespace-only lists.
  Its resolution section offers Draft (336), Fast (672), Standard (1008), High
  (1344), and Ultra (1680); the project remembers the selection.
  Valid lists produce
  full-resolution regions. They appear over the source artwork, including holes
  and disconnected islands. **▷** selects an existing region or creates a missing
  one. Region previews no longer occupy a separate image in the Layers panel.
- Every source-layer row reports **Regions current**, **Regions stale**,
  **Regions missing**, or **No region prompts**. **Recalculate all regions** in
  the Source/Nodes upper bar rebuilds every prompted source layer in one
  cancellable operation using the current resolution and region outline.
  Before processing, it counts the complete workload: mask requests, source
  boundaries, per-layer separation, and part-boundary batches. The loading area
  shows total layers/prompts, reusable results, masks to generate, and overall
  completed steps separately from the current stage's counter. Part batches
  include every discovered island and remainder without changing the total.
  Remaining time uses measured rates for each operation and the remaining pixel
  workload. It shows **estimating…** until the remaining stages have timing
  samples, and again if a running step outlasts its estimate. Applying the results
  stays below 100%; completion or cancellation clears the loading area.
- The Inspector contains the **All created regions** picker. The **Edit curves**
  tab beside it contains bulk vertex/edge actions and selected-region Bezier
  options. **Regions** toggles the canvas overlay, **Points** enables vertex and
  handle editing, and **New region** starts a manually drawn closed cubic region.
  See [Bezier regions](bezier-regions.md) for drawing and processing details.
- Changes participate in undo/redo, appear in Nodes, and survive project save/load.
  Press **Process** to update final cuts. Previewing alone does not change them.
- Folders, output groups, and an empty selection show an instruction to select
  one source pixel layer. Region overlays follow the selected source and visibility.

The `--layer-prompts-test` harness covers creating lists on multiple layers,
editing in Source and Nodes, mode switches, undo/redo, and portable reload.
Its screenshot and report are written to `artifacts/layer-prompts-test/`.
The `--regions-test` harness covers shared edits, canvas regions, vertex undo/redo,
manual drawing, output transfer, and portable reload in `artifacts/regions/`.

- Drag **Layers** by its header to move the floating panel. Resize its right or bottom edge.
- Drop it at the left edge to dock there, or over the right inspector to add a **Layers** tab.
- The **⇥** button switches between floating and an inspector tab.
- **Layers** in the upper bar hides or restores the panel. Its position and dock location
  are remembered locally when the app closes.
- Click an **eye** to hide a layer or folder; click its **slashed eye** to show it again.
  A folder's visibility preserves every child's own eye setting.
- Click **◇** to isolate a layer or folder; **◆** exits that isolation. Isolating a cut
  can preview it without changing the visibility settings of its containing folders.
- Expand or collapse folders using either the folder icon or the three-line accordion icon.
  The folder closes when its children are folded. Searching also reveals matching children.
- In Source, selecting a layer traces its visible pixels on the canvas with a 1 px
  animated black-and-white outline; folders and PSD groups trace their contained
  layers. In Output, only an explicitly selected cut is outlined—selecting a parent
  or folder never outlines all its visible children. Click a visible cut directly
  on the Output canvas to select and reveal its row. Transparent pixels click
  through to the next visible cut underneath.
- **📁** creates a folder. Rename it in **Inspector**, then drag rows onto it or use
  **right click > Move to folder**. That menu also moves rows outside custom folders.
- Drag an Output cut above or below another cut under the same source to change its
  stacking order. The insertion edge is highlighted while dragging. Dropping across
  subfolders also moves the cut into the destination subfolder. Canvas compositing,
  project save/reload, reprocessing, and PSD export retain the chosen order.
- **Layer > Merge down** or **Ctrl+E** combines the selected Output cut with the cut
  immediately below it in the same source and subfolder. The merged cut occupies
  the lower stack position, keeps the selected cut's identity, and supports undo,
  save/reload, recalculation, outlined preview, canvas selection, and PSD export.
- **🗑** removes the selected custom folder while keeping all its layers.

Source folders organize top-level PSD layers or whole PSD groups. Original PSD group
membership and source nodes remain protected. Output folders organize cuts inside their
original character folder. The layer layout, folder visibility and membership survive
project save/load and reprocessing. PSD export includes the output subfolders and their
visibility settings. Source organization does not change which prompts are processed.

## Implementation provenance

Reference files in `C:/projects/TracerLab/tracerlab/src/TracerLab.App/`:

- `MainWindow.xaml`: `LayerActionButtonStyle`, `LayerVisibilityIconTemplate`,
  `LayerVisibilityButtonStyle`, `WorkspaceTabItemStyle`, Layers panel header and rows.
- `MainWindow.xaml.cs`: `DragWorkspacePanel`, `PanelDragThumb_DragCompleted`, and
  panel docking behavior.
- `MainWindow.PanelTabs.cs`: separate inspector tabs and panel reparenting.
- `Workflow/DocumentLayer.cs`: isolation and raster type glyphs.

Cuttr maps those resources to its existing theme brushes and provides its own PSD
folder model, immutable source-node rules, persistence and export integration.

Validation: `tests/test_layer_folders.py` covers folder ownership, portable state,
source compositing, cached reprocessing, and nested PSD visibility. The application
`--layers-test` harness exercises the actual drag handle, eye buttons, folder drop
handler, docking, isolation, folder management, saving, processing and PSD export.
Reports and rendered screenshots are in `artifacts/layers-test/`.

The completed panel run passed 20 WPF checks. All 25 Python regressions and the
16 existing WPF audit checks passed. The exported example was reopened separately:
all 46 cut layers retained their exact RGBA pixels, offsets and intended folder nesting.
The Release build completed with zero warnings and errors.
The 17 existing worker-recovery and control-review checks also passed with the new panel.
