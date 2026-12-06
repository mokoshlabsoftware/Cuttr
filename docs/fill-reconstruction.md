# Reconstruct a layer fill shape

Use this workflow when a layer needs painted pixels behind an occluder. In Bed Games, Head owns the reconstructed scalp and Hair remains the foreground artwork.

1. Save the current project. Use `list_mask_layers` to identify the owner. Head needs its bald fill shape silhouette and Hair assigned as its occluder.
2. Call `prepare_fill_shape_reconstruction(source_path, layer_id, output_dir)`. It returns an isolated PNG, a guide PNG at the same native resolution, the canvas origin, size, and a registration token. The guide marks missing or covered pixels inside the fill shape. Visible skin, eyes and ears supply context.
3. Give the guide to the agent's image generator. For Bed Games the prompt is “Replace magenta with the rest of the image. Paint the bald olive-green scalp and continue the existing forehead, temples and skin. Preserve the face, ear, silhouette, framing and transparent margins.” Inspect the landmarks. If the generator scales the entire frame proportionally, pass `scale_to_guide=true` to register it at the guide dimensions and retain its native pixels. Re-register or regenerate a shifted or cropped result before attaching it.
4. Call `attach_fill_shape_reconstruction(source_path, layer_id, generated_path, output_dir, guide_registration)`. Use the same input project and token. The tool rejects an outdated guide and saves a new portable project. It embeds the entire generated PNG and creates a Reconstruct fill shape effect with its own editable mask. Outline and feather default to two source pixels each. Open the effect under its owner to adjust the lattice, color, blur, outline and feather. [Layer effects](layer-effects.md)
5. Open the returned project and isolate Head to inspect the result. Inspect Hair separately and check the layered composite. Derived pieces sample the reconstructed parent. The designated foreground occluder retains its original source colors. Later attachments paint over earlier ones.

In **Preferences → Reconstruction**, choose the guide color (default `#FF00FF`), and outline and feather (0–64 source pixels). The MCP tools read the saved Windows preferences. Optional `fill_shape_color`, `outline_px`, and `feather_px` arguments override them for one operation.

In the desktop app, **Output layers** shows reconstructions merged into their owners, as they appear in the exported PSD. **Working layers** retains the full editable attachments. Use **SAM 3 preview** to drag a search rectangle on any artwork layer and test a text prompt. The mask is a temporary overlay.

To turn generated details such as eyebrows into editable layers, follow [Extract a layer from a reconstruction effect](extract-from-reconstruction.md).

## Latent parents

Divide keeps the original layer and creates the named piece and its remainder. The original becomes **Latent** in the Layers panel. Select its row to run actions, or click its isolation diamond to see the parent artwork. Leaving isolation restores the regular composite. Editing a latent working layer's curves opens isolation. Source corrections and attached pixels propagate to descendants during recalculation. Initial images retain their read-only protection.

A latent parent stays in the project when empty and is omitted from PSD export. A working layer with a fill shape or copied child can still contribute its own visible artwork. Divide records explicitly when the parent becomes latent.
