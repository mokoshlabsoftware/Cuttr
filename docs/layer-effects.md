# Layer effects

In **Working layers**, click the effects icon beside a working layer, reconstruction, or folder, then **Add effect**. Click the effect name to edit its properties. The eye bypasses one effect. Drag its name or use the arrows to change the order. The remove button deletes it. Undo and Redo include effect changes. **Preferences → General → Display mini values in effect rows** controls the compact numeric fields. Press Enter to commit a number, or leave its field.

Effects run from the first displayed row to the last. A working layer processes its own pixels first, then composites its visible reconstruction attachments. A child derived from those pixels samples the result. The designated foreground occluder keeps its original evidence. Initial images remain the project's read-only source.

## Reconstruct fill shape

Select **Head → Reconstruction → Reconstruct fill shape** to edit the effect in the Inspector. Each attachment stores the entire generated PNG and the rectangle that registers it to the document. The effect applies these controls in order.

1. **Lattice FFD** moves the generated pixels in the registered frame. Use the lattice button to show its handles on the canvas. Choose the row and column counts independently. Changing their spacing leaves the existing deformation intact. Drag a handle to adjust the warp at the new spacing. Reset lattice restores the original mapping.
2. **Selective Color** applies Cyan, Magenta, Yellow and Black corrections independently to six hue ranges, Whites, Neutrals and Blacks.
3. **Brightness and contrast** adjust the generated image from −100 to +100. Zero keeps the original value.
4. **Smart Blur** smooths similar colors within a radius measured in source pixels. The threshold determines how different neighboring colors can be. A zero radius bypasses the blur.
5. **Reconstruction mask** applies its own Bézier curve, outward outline width and feather. Use Edit reconstruction mask to move its anchors. The owner's outline and fill shape buttons edit their respective curves.

The settings sections open collapsed. **Show effects** starts enabled. Toggle it to compare the reconstruction with the stored generated pixels in the scene. The comparison affects the preview only. Use the effect row's eye to change the saved or exported result.

Use the layer-row buttons to show boundaries and anchors independently. Slider edits display a reduced-resolution preview while the full-resolution owner and descendants render in the background. A newer edit supersedes an earlier render.

Switch off the effect to inspect the full registered image inside the owner frame. Switch off the attachment to inspect the underlying artwork. Removing and adding Reconstruct fill shape again traces a fresh mask from the owner's current fill shape coverage. Save the Cuttr project to retain the generated source and effect parameters. Old projects that stored a cropped patch retain the pixels available in that file. Areas outside that crop can be recovered by reattaching the original generated image.

Agents can use `list_layer_vertices` and `move_layer_vertices` with `shape="reconstruction"` in document coordinates. For multiple attachments, supply an `attachment_id` from the owner's `reconstruction_ids` in `list_mask_layers`.

## Whole folders and PSD export

A folder stack processes the combined visible pixels of its members, in canvas order. Child folder effects run before parent folder effects. A blur can therefore cross the boundary between two child layers. Latent parents stay out of the ordinary composite. Directly isolating an individual layer lets you inspect it before ancestor folder effects. The filter frame is the union of visible member frames. Its size bounds glows, blurs and distortions.

A Cuttr project retains editable children, their order, and all effect settings. PSD export writes an enabled folder stack as a rendered pixel layer in its named group, preserving appearance across Photoshop readers. A folder with no enabled effects exports its individual children. **Output layers** previews the rendered artwork. The PSD also includes each reconstruction as a hidden pixel layer at its document position, rendered with its full effect stack, paint and Cuttr-generated alpha, including images attached to hidden or latent owners.

## Achimeld renderer and references

Cuttr uses the Achimeld layer effect renderer from revision `e9f9bc8a336c20a6be1aa423f02d35d286d49469`, under Apache-2.0. Its eleven layer effects are Color Overlay, Gradient Overlay, Outline, Shadow, Inner Light, Outer Light, Box Blur, Skew, Perspective, Pinch and Lens Blur. Cuttr also ports Achimeld's Selective Color adjustment and supplies Smart Blur and lattice FFD. Achimeld scales native effect distances against a 512-pixel-high frame. Reconstruction mask distances and Smart Blur use actual source pixels.

The original authoring references are copied here for comparison. Their application-wide settings, gradient library, and screenshots describe Achimeld.

| Subject | Upstream guide |
| --- | --- |
| Effect row controls and reordering | [Effect rows](achimeld-effects/effect-rows.md) |
| Appearance and spatial parameters | [Icon effects](achimeld-effects/icon-effects.md), [spatial effects](achimeld-effects/icon-spatial-effects.md) |
| Layers, adjustments and folders | [Icon layers](achimeld-effects/icon-layers.md) |
| Sliders, compact values and layout | [Numeric sliders](achimeld-effects/numeric-sliders.md), [preferences](achimeld-effects/preferences.md), [UI template](achimeld-effects/ui-template.md) |
| Gradients | [Gradients](achimeld-effects/gradients.md), [Gradient Explorer](achimeld-effects/gradient-explorer.md) |
| Visual checks | [Screenshot checklist](achimeld-effects/screenshot-checklist.md) |

The Windows x64 bridge and its Rust sources live in [backend/achimeld_fx](../backend/achimeld_fx/). Build with `cargo build --manifest-path backend/achimeld_fx/Cargo.toml --release --locked` and place the resulting cuttr_achimeld_fx.dll alongside Cargo.toml. The included DLL is used by the desktop and MCP workers.
