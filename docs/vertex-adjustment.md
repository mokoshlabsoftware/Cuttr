# Adjusting Bézier vertices

Use this workflow when a piece already exists and its cut misses a painted edge. In Bed Games, the editable piece is **Hair**, the original artwork supplies the hairline reference, and **Head** shows what the cut exposes when Hair moves.

## Find the edge at working size

1. Open the saved project and choose **Hair → Edit outline shape**. Turn on **Regions** and **Points**. For a scalp correction, choose **Head → Edit fill shape** instead.
2. Show the original artwork underneath the active outline. You can hide the rendered pieces in the Layers panel while keeping the selected layer's outline active. Zoom into one recognizable feature, such as the triangular opening above an eyebrow. Start around 200–400% and pan along the edge.
3. Capture the canvas before editing. Include the anchors, the painted edge on both sides, and a landmark such as the eyebrow. Record the zoom and center so the after view matches.

## Move a short run of anchors through MCP

1. Use `list_mask_layers` on the saved project to get the working layer ID and the original image ID. Use `snapshot_region` on the **original** with canvas `bounds` to see its native pixels. The returned crop origin maps crop pixels back to the document.
2. Call `list_layer_vertices` with the working layer ID, `shape="outline_shape"`, and the same bounds. The result gives stable vertex IDs, contour order, and both handle positions. Coordinates are absolute document pixels. At 300% an on-screen shift of 12 pixels corresponds to 4 document pixels when the display scale is 1:1. Measuring in the native crop avoids display-scale conversions.
3. Identify the tip and the two edges meeting there. Follow the painted transition into the neighboring anchors. A shadow cast onto the forehead can continue beyond the hair tip. Check both colors in the original before placing the anchor.
4. Send the affected IDs and their new absolute positions together. For example, a `move_layer_vertices` request for one anchor takes this form. Substitute the paths and IDs returned for your project.

   ```json
   {
     "source_path": "D:/art/figure.cuttr",
     "output_dir": "D:/art/revisions",
     "layer_id": "<Hair layer ID>",
     "shape": "outline_shape",
     "vertices": [{ "id": "<vertex ID>", "x": 4680.5, "y": 610 }]
   }
   ```

   The output directory must exist. Handles translate with each anchor. The tool saves a new project and returns its path. Use that path for the next inspection or batch.

## Check what the edit changed

Reopen the returned project and capture the same view with the same underlay and point visibility. Inspect the curve **between** anchors for bumps, especially near pointed strands. Isolate Hair to check the cut alpha, then isolate Head and turn off Regions to inspect the rebuilt underpaint for hair-colored remnants. Restore the composite to judge the result at normal viewing size. Record which section you checked before moving to the next strand.

In the desktop editor, use **Anchor** mode to click a point or drag a box around several points on one shape. Drag a selected point to move the group. Double-click a line to insert an anchor. Curves move during the drag and releasing it queues the pixel rebuild.

Divide fits each shared stretch of the mask boundary once. The two outlines follow the same cubic in opposite directions. Drag or subdivide the edge from either layer. Deleting an interior anchor reconnects both outlines with one shared edge. Deleting the end of a shared cut moves its junction to the surviving neighbor on the active layer and extends the other outline to meet it. Both layers rebuild together, and one Undo restores both. Fill shape anchors remain independent. Open **Debug** in the layer Inspector to inspect a selected anchor and its partners. Drag the handle below the report to adjust its height.

Drag a tangent handle to reshape a stitched curve. The matching handle follows during the drag, even when its layer is hidden. At the end of a shared curve, the handle on the adjoining unshared edge is independent. Escape restores the guides on both layers.

Older Divide projects can store shared anchor positions with separate tangents. When their original curves match, Cuttr restores the shared edge on open. It preserves the authored edit at each end. If both owners changed the same handle differently, it uses the larger change relative to the original anchor-to-handle vector.

## Separating a cast shadow

For Hair casting a shadow on Head, choose the Head layer as the receiver. Its fill shape supplies the scalp silhouette, and its assigned covering layer is Hair. Use the original-resolution crop to sample one lit skin color and one shadow color on the same material.

1. Generate a mask of the visible cast shadow on the skin. Use `refine_cast_shadow_mask` with the crop's document bounds and both RGB samples to align the guide to the painted edge. Extra document-coordinate seeds can include an isolated strand's shadow. Inspect the returned receiver-sized PNG.
2. Call `separate_cast_shadow` with that PNG, the same receiver and colors, an output directory, and the layer name. Open the returned project. The tool removes the measured darkening from Head, inserts a transparent shadow overlay, and extends it beneath Hair inside the scalp footprint.
3. Hide Hair. Toggle the shadow to compare the clean skin and extended shading. Show Hair again and check the eyebrow and eye detail at high zoom. Adjust the visible shadow outline and its hidden fill shape independently using `move_layer_vertices`. Use `set_layer_fill_shape` to replace the extension with a registered mask or disable it.
# Smoothing an existing layer

In **Edit curves → Verts**, choose **Smooth and reduce anchors** to refit the current outline or fill shape. The status bar reports its anchor count before and after the edit. The fitter merges short, irregular runs into straight segments or cubics within a 1.5 source-pixel tolerance, tightened on small loops. Shared edge endpoints, handles on shared spans, and changes of boundary type are protected. Undo restores the previous geometry. Opening a project preserves hand-edited curves.
