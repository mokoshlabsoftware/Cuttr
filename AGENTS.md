# Agent access through MCP

Use MCP for tasks that would otherwise require controlling the desktop. When
an existing tool cannot perform an action or inspect its result, build and
verify the missing MCP capability, then use it to complete the task. This
applies to opening and saving the current document and to visual checks.

# UI copy guidance

When explanatory text merely describes what a UI element is or how it works, do
not leave that prose permanently visible in the interface. Use a compact `?`
help icon with an accessible hover tooltip instead. Keep essential actions,
validation messages, errors, and status updates visible when the user needs to
act on them immediately.

# Region expansion

Apply the full region outline directly to each SAM selection's evidence before
Bezier tracing and cut ownership. Named regions and their islands may overlap;
sibling evidence, shared boundaries, and nearby outlines must not reduce this
dilation. Use the same behavior for layer creation, document recalculation, and
refit. Keep original masks immutable and exclusive cut ownership separate.
Only the unlabeled remainder yields to named outlines.

# Layer workflow

Run every raster-derived editable Outline shape and Fill shape through Cuttr's
raster-to-shape Bézier synthesis. Use the same fitter during creation, refit,
and recipe replay. Keep the exact raster ownership trace as internal pixel
evidence. Inspect the editable anchors as well as the rendered silhouette,
especially on diagonals, small tips, holes and shared edges.

During separation analysis, identify the cuts that will act as pivots. At each
articulated limb joint, add an elliptical cushion to the native Fill shape of
the segment that continues behind the moving piece. Center it on the cut,
span the local limb width from one cut endpoint to the other, and adjust its
depth along the limb to cover the intended bend. Use the same rule at a visible
substrand fork, sizing the ellipse to the fork base on the retained trunk.
Use nearby pixels of the same material and preserve existing Fill shape edits.
Inspect the joint with the moving piece hidden, then check it at rest and
through its intended swing for gaps or a protruding cushion.

## Hair strand policy

Keep a visible, continuous main trunk from the root to its primary tip when
subdividing a strand, including FringeMain. Extract a small side strand only
where it visibly forks from the trunk. Make a short cut across the base of
that branch. Keep highlights, shading and unforked hair on the trunk. A strand
without a visible fork stays whole. Preserve the original as a latent source.
Add local automatic underpaint beneath each fork on the trunk's own Fill shape.
Inspect the trunk with branches hidden and check the assembled hair at rest.

Treat layer and folder names as editable display labels. Store dependency,
merge, and reconstruction references by persistent IDs. Use anchor IDs for
geometry correspondence across edits and project reloads.

Show source layers before their derived layers in the Working layers creation
view. Indent later generations more deeply. Use recorded recipe order and
persistent dependency IDs for chronology, including merge inputs. Preserve
composite and PSD stacking independently of that view.

Eye division names the retained layer and folder `head no eyes`. Face extract
is one prompt package. From an intact head, divide the eyes first. From the
retained head, extract ears, mouth and nose into a deeper Face extract folder.
Keep the remaining layer named `head no eyes no mouth no ears`. Create a
native fill shape on that remaining layer with an editable reconstruction effect using the prompt
`keep the missing areas empty with just skin color and no other details`.
Keep the package available in offline Help, About's prompt list and recipe drafts.

Imported artwork lives in the blue, read-only Initial images folder. Divide
is the layer creation operation. Name the first part and its remainder, locate
only the first part with SAM 3, then generate and inspect the final mask on a
native-resolution crop. Register that mask in source coordinates and call
`divide_layer`. The remainder is the Boolean complement of the same mask.
Keep the input as a hidden pixel dependency and organize the new editable
pieces in a branch folder. Either output can be divided again. Apply the
relative island cleanup to each side independently.

Divide keeps the named part together, including its disconnected elements and
interior holes. Automatically split every surviving disconnected remainder
element into its own editable layer after island cleanup. Give each element
a directional suffix and its own native Fill shape. Preserve source IDs and
assign underpaint to the corresponding surface. Apply this policy to desktop,
MCP, and new recipes without asking for confirmation.

Creating supplemental layers instead of using the owning layer's native Fill shape
capability is strictly forbidden. This includes donor copies, separate skin
or gap-fill layers, and folders of underpaint helpers. Store editable fill
geometry and automatic pixels on the layer whose surface continues into the gap.
Use **Fill shape** and **Outline shape** in the application, MCP and documentation.
For a multi-part division, create all named parts from one source in one operation
and initialize a native editable fill shape on every output, including the remainder.

A layer can have an editable fill shape. Initialize it from
the outline shape. Use nearby source colors to fill transparent areas or underpaint
beneath a specified dependent layer. Preserve the occluding layer's original
pixel evidence when the parent is filled.

After each extraction, isolate the layer that retains the exposed surface.
Every split must give its immediate remainder an editable **Fill shape**.
For overlapping hair, extend that shape beneath the removed strand using
the remainder's own colors. Verify the added pixels with the strand hidden.
Before dividing the remainder again, inspect
what would be visible if the extracted part moved away. Where it uncovers a
continuing surface, extend the remainder's own editable fill shape over that
surface and use nearby pixels of the same material for automatic fill.
Preserve intentional openings and any existing fill shape edits. Check the
remainder in isolation, then check the assembled
artwork. Apply this review to desktop, MCP and recipe-driven extractions,
including intermediate remainders that later become latent.

For a hidden anatomical part, use the agent's image generator to infer the
whole underlying silhouette in the registered parent crop. Apply that mask
with `set_layer_fill_shape` on the parent and pass the covering child's ID. For
a Head with Hair, include the bald cranium, face and ears in the Head fill shape
and use `full_silhouette=true` to give the isolated Head that footprint.
Isolate Head to inspect the result and select a fill shape vertex to see its handles.

Two cuts can share a Bézier outline edge. Match the endpoints and handles in
document coordinates, then regenerate both layers after an edit. Keep fill shape
curves independent of shared outline geometry.

For manual or MCP corrections to an existing cut, follow the
[vertex adjustment workflow](docs/vertex-adjustment.md).

# Latent layers and reconstruction

Divide keeps its input as a latent pixel source. Keep its identity, geometry,
reconstructions, and dependency links in the project. Exclude it from normal
composites and PSD output. The Layers row remains actionable and direct
isolation reveals its pixels. Rebuild descendants after changing the parent.
For registered generated underpaint, follow [fill reconstruction](docs/fill-reconstruction.md).
For details drawn from a specific reconstruction effect, use the
[reconstruction extraction workflow](docs/extract-from-reconstruction.md).

# Application style

Use a neutral grayscale palette and square corners throughout the interface.
Adjacent toolbar actions fill their bar, sit flush, and share its resting color.
Use the shared borderless button template. Hover and keyboard focus exchange
the resting background and foreground, including the actual icon or label.
Keep each control's reversible eased transitions at 150 ms for the body and
200 ms for the ink. Keep selected, disabled, and mid-transition text legible.
Generate monochrome UI icons in 2×2, 3×3 or 4×4 image sheets, following
Achimeld’s icon policy. Keep the original sheets and use their transparent
alpha masks in the shared icon atlas. Bind the ink to the control foreground
so hover, focus and disabled states stay legible. Keep the scissors transparent.

# Working versions

Root `CHANGELOG.md` is the single source for the compiled four-part working
version (`major.minor.commit.change`), shown in the title bar, Windows title,
About, and offline Help change log. Rebuild after updating it.

After each completed coherent change, run
`scripts/Update-Version.ps1 -Kind Change -Summary '<user-facing change>'` once.
Before a new commit, use `-Kind Commit` once to advance the third component
and reset the fourth. Include the history in that commit. Reuse the pending
entry on a failed commit retry. Amends, builds, reviews, and generated-file
cleanup do not advance the version. Change the release series explicitly.
Preserve older entries and validate with `scripts/Update-Version.ps1 -Kind Check`.
