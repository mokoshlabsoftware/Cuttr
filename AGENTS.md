# Agent access through MCP

Use MCP for tasks that would otherwise require controlling the desktop. When
an existing tool cannot perform an action or inspect its result, build and
verify the missing MCP capability, then use it to complete the task. This
applies to opening and saving the current document and to visual checks.

After finishing work that produces a new deliverable file, open that file
through MCP before reporting completion. For a Cuttr project, verify that the
editor opened the finished file in a tab in the running editor.

# UI copy guidance

When explanatory text merely describes what a UI element is or how it works, do
not leave that prose permanently visible in the interface. Use a compact `?`
help icon with an accessible hover tooltip instead. Keep essential actions,
validation messages, errors, and status updates visible when the user needs to
act on them immediately.

# SAM 3 is strictly preview-only for agents

Use SAM 3 only for a temporary, read-only location preview. A preview can save
time and tokens when locating broad features such as a head, body, hand, arm,
leg, shoe, or mass of hair. Only the approximate location or crop bounds may
carry forward. Take the native-resolution crop from the original artwork.

Agents are strictly forbidden to use SAM 3 to create a mask or any other
content for a user's file. Never import, save to the project, trace, refine,
combine, or reuse SAM output as cut evidence, pixel ownership, an Outline
shape, a Fill shape, a reconstruction, a recipe input, or an export. Generate
the extraction mask from the original crop with image generation, register it
in document coordinates, and inspect its boundaries against the original pixels.
Read the saved Common settings for new cuts. The extracted outline expands by
3.5 native pixels by default to include painted borders on the moving part.
Keep the registered input unchanged and fit the editable Béziers to the new
ownership boundary. Inspect the part and its remainder separately for leftover ink.
For a generated cut that follows the image silhouette, use the alpha magnet
(15 native pixels by default). Match aligned mask curves to the source alpha Bézier anchors or
intervening cubic spans. Inspect both owners with the other hidden, including
faint edge pixels. Preserve interior cut lines and openings between surfaces.

Inspect fingers, toes, individual hair strands, strand forks, and other fine
details directly at native resolution. Identify their edges and attachments
from the artwork. SAM 3 is unreliable for locating or separating these details.

# Region expansion

For existing selections in the editor, apply the full region outline directly to the selection's evidence before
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

For full illustrations start from the original with `full_head_and_body_extraction`.
First ask whether the user wants a detailed head cut. If declined, separate Head with the registered whole-head mask, keep it intact and process only Body. Run the hair, face, mouth and strand stages only for an explicitly requested detailed head.
Offer a labeled infographic of predicted parts and ask about articulating visible
fingers and toes. Queue the selected digits for division. Begin full head
extraction by dividing Hair from `head_without_hair_raw`. During full hair
extraction register an image-generated bald scalp with both complete brows.
Keep that attachment hidden and use it only as the pixel source for the brows.
Extract separate left and right brows from that reconstruction into the face. Subtract the original brow strokes from the hairless head and retained face before applying skin Fill shapes. Hide both extracted brows and inspect the underlying surfaces.
Inspect each brow in isolation for stray eyelid or lash strokes. Register
the original visible brow paint for skin reconstruction wherever it extends
beyond the generated brow mask. Check the assembled face for doubled brows.
Process major locks first, full face extraction second, and visible strand
forks last. Include both eyelids separately from their lash lines.

During separation analysis, identify every articulated cut and both owners.
During limb assessment, inspect each hand, foot and grip for held or carried
items. List each visible item by name alongside the predicted body parts,
identify the holding limb or limbs, and plan the item as its own editable cut.
For example, list the hand and the phone separately. Include item names in
the optional infographic. Keep the grip's occlusion order and inspect the
item and the holding surface separately after division.
Every held item must own a native, editable **Fill shape**. Register the whole
item silhouette, continuing its edges and material beneath the fingers or other
covering parts of the grip. Preserve intentional openings such as handle holes.
Hide the holder to verify the filled item in isolation, then inspect the grip
reassembled. Repair any missing material before accepting the split.
Add an elliptical cushion to each owner's native Fill shape. Middle segments
accumulate cushions at both ends. Include the attached ends of hands, feet
and digits. Bridge the entire curved shoulder seam to the torso cushion.
Reject new gaps in the retained surface or the assembled model. Correct the
cut and repeat the isolation, rest and swing checks. Center each cushion on the cut,
span the local limb width from one cut endpoint to the other, and adjust its
depth along the limb to cover the intended bend. Use the same rule at a visible
substrand fork, sizing separate cushions on both the stem and the detached strand to the same fork base.
Carry the local painted bands of each strand across its cushion from the cut edge.
Initialize new joint and strand cushions with the blur and size from Common
settings (10 px and 90% by default). When a Fill shape group has blur, render
it at its saved percentage of its editable size about its own center before
feathering its alpha. Keep the saved anchors at their authored positions.
Inspect both owners in isolation for flattened highlights and dark strokes. Check
their Fill shape anchor counts as well as their Outline shapes, and refit long
pixel staircases while preserving fork tips, holes and shared edges.
Use nearby pixels of the same material and preserve existing Fill shape edits.
Inspect the joint with the moving piece hidden, then check it at rest and
through its intended swing for gaps or a protruding cushion.

## Hair strand policy

Keep a visible, continuous main trunk from the root to its primary tip when
subdividing a strand, including FringeMain. Extract a small side strand only
where it visibly forks from the trunk. Make a short cut across the base of
that branch. Keep highlights, shading and unforked hair on the trunk. A strand
without a visible fork stays whole. Preserve the original as a latent source.
Review every major lock and the retained hair base in isolation for visible forks before marking hair strand extraction complete. Verify the resulting editable strands by name in Working layers.
Trace every visible tip to its base on the isolated fringe, face-framing locks and rear hair. Record the named outputs for each fork or a reviewed no-fork finding. Add a distinct editable cushion to each owner at the shared cut. Apply a small, independently adjustable alpha box blur to each cushion. Inspect the branch and stem separately, then check the assembled hair at rest and through its swing.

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
is the layer creation operation. Name the first part and its remainder. For a
broad part, an optional SAM 3 location preview can guide the crop. Generate
the final mask with image generation from the native-resolution artwork crop,
inspect it against the original, register it in source coordinates, and call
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

Always include every registered reconstruction as a hidden PSD layer, including
attachments on hidden or latent owners. Render its full effect stack, registered
position, paint and Cuttr-generated alpha for Photoshop. Keep visible effects
baked into the normal artwork composite.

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
