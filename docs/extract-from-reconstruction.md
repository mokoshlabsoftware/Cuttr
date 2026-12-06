# Extract a layer from a reconstruction effect

Use **Extract from reconstruction…** when a detail belongs to generated artwork. For the Goblin Girl, the `HeadNew` reconstruction contains both eyebrows. Each brow can have its own outline, visibility and PSD layer while continuing to sample that specific reconstruction.

## Choose the pixel source

Select the **Reconstruct fill shape** effect on the attachment that contains the detail. Cuttr samples the embedded image in its registered document frame. It applies the enabled effects up to and including the selected effect, so its lattice, color adjustments and blur carry through. Effects later in the stack, attachment paint and the owner's composite are outside this source.

By default the full registered image is available. For example, a scalp reconstruction can contain a whole face, including eyebrows outside the scalp mask. Enable **Use effect mask** to apply the selected effect's own outline and feather to the source as well. The eye on an effect bypasses that processing stage. The eye on the attachment controls its appearance on the owner. The extracted layer has its own visibility.

## Desktop

1. In **Working layers**, select the owner's **Reconstruction → Reconstruct fill shape** row. For the Goblin Girl example, open `example/fringemain/goblin girl.cuttr` and use **HeadNew**.
2. In the Inspector, choose **Extract from reconstruction…**. Pick a PNG mask matching the registered reconstruction frame or the whole document canvas. White selects the feature, black excludes it. A transparent PNG can use alpha for the selection.
3. Enter a layer name such as **Right eyebrow** and choose the mask setting. Confirm, then isolate the new layer to inspect its pixels and outline.
4. Return to the same effect and repeat with the second brow mask to create **Left eyebrow**. A single mask covering both brows creates one layer containing both shapes.

Extraction copies the selected detail. Hiding the extracted layer can still leave an eyebrow visible on the head. To check the extraction itself, isolate it. Its **Family** tab links back to the source effect. Edits to the effect rebuild the selected pixels within the layer's outline. After a lattice change moves the feature, adjust that outline if needed.

## MCP

1. Call `list_mask_layers(source_path)`. On the owner, `reconstruction_effects` maps each attachment ID to its reconstruction effect IDs. Keep the owner, attachment and effect IDs together.
2. Call `snapshot_reconstruction` with `source_path`, `output_dir`, `layer_id`, `attachment_id` and `effect_id`. The returned PNG contains the source for extraction at its registered resolution. Its `bounds` are document coordinates. Use the same `use_effect_mask` setting here and during extraction.
3. Locate the brow on that PNG. For SAM, pass the PNG path to `snapshot_region` with an eyebrow prompt. Inspect the native-resolution crop and prepare the final mask. Coordinates returned for this standalone PNG are local to the reconstruction.
4. Call `extract_from_reconstruction` with the original project path, the same three IDs, the final `mask_path`, a `name` and an existing absolute `output_dir`. For a full reconstruction-sized mask, use `mask_space="layer"`. For a document-sized mask, use `mask_space="canvas"`. For a crop, leave `mask_space="auto"` and supply `mask_bounds` in document coordinates.
5. Use the returned `.cuttr` path as the next call's `source_path` to add the other brow. Inspect each returned layer's `reconstruction_source`. Its `pixel_parent_id` is empty because its pixel dependency is the effect. The project saves these references by ID, so renaming the owner or either brow preserves the links.

### Goblin Girl crop example

The `HeadNew` reconstruction in the `fringemain` example starts at document pixel `(3619, 351)`. Add that origin to both corners of each crop. Right and bottom are exclusive. The layer names below use the character's right and left.

| Layer | Crop on the reconstruction PNG | Mask size | Document `mask_bounds` |
| --- | --- | --- | --- |
| Right eyebrow | `[575, 438, 952, 610]` | 377 × 172 | `[4194, 789, 4571, 961]` |
| Left eyebrow | `[1035, 300, 1252, 475]` | 217 × 175 | `[4654, 651, 4871, 826]` |

Within each crop, select the dark brown brow strokes and inspect the tapered ends at native resolution. Keep the olive skin, eyelid and eye makeup outside the selection. After extraction, isolate each layer and compare it with the same crop from `snapshot_reconstruction`. Save and reopen the project to check the outlines and source-effect links.

The corresponding MCP arguments have this form. Substitute the absolute paths and IDs returned for your project.

```json
{
  "source_path": "D:/art/goblin girl.cuttr",
  "output_dir": "D:/art",
  "layer_id": "<HeadNew layer ID>",
  "attachment_id": "<HeadNew reconstruction attachment ID>",
  "effect_id": "<Reconstruct fill shape effect ID>",
  "mask_path": "D:/art/right-eyebrow-mask.png",
  "mask_bounds": [4194, 789, 4571, 961],
  "name": "Right eyebrow",
  "use_effect_mask": false
}
```
