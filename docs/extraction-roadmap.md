# Full head extraction roadmap and audit

| Milestone | Implementation | Acceptance check |
| --- | --- | --- |
| Major hair and small forks | Review each frontmost lock, its exposed remainder and the forks on its trunk. Record the native masks and local Fill shapes in the division recipe. | Inspect separate branch and stem cushions, then check their swing. Follow the trunk from root to primary tip. Check that the input survives as a latent source. |
| Complete face | Divide both eyes, including upper and lower eyelids. Extract ears, mouth and nose from the retained head. Sample each brow through its registered reconstruction effect and cover its former location on the skin. | Isolate each brow, both eyes and the retained skin. Inspect the effect IDs after reopening the project. |
| Full head | Divide the intact head, reconstruct the scalp and brows, separate major locks, extract the face, then detach hair forks. Publish the project after the last stage succeeds. | Exercise the registered MCP command. Reopen the result, export a PSD and check that a failed package leaves the original intact. |
| Native Fill shape authoring | Insert a circle, rectangle or rounded square by dragging its bounds. Keep each contour in an independent fill group. | Edit anchors, delete one overlapping contour and undo. Compare the other contours by anchor ID and coordinates. |
| Offline command wiki | Use one command reference for About and MCP help. Embed the Goblin Girl extraction tree and its layer previews. | Search by exact MCP command. Expand an eye or hair lock and inspect its preview using pointer or keyboard. Compare the index with the server registry. |

## Roadmap audit decisions

- The full-head input is an intact head and a registered plan for hair, scalp, brows and face. The wiki describes preparing those inputs. An eye map and reviewed masks provide the extraction evidence.
- The original reconstruction must remain available when eye division makes its owner latent. The skin reconstruction carries the brow-removal mask in its recipe. Brow layers keep their original effect IDs.
- Hair cuts retain all surviving elements by default. Explicit separation gives each element a directional name and lets the artist choose which one to continue cutting. A reviewed joint mask supplies underpaint only beneath removed hair.
- Hand-inserted primitives start as editable cubics. Raster-derived outlines and underpaint continue to use the raster-to-shape fitter. Existing Fill shape edits and their anchor IDs survive insertion and deletion.
- The reference previews come from the Bed Games Goblin Girl project in `example/fringemain`. Each image in the tree is an isolated layer or registered reconstruction, rendered with Cuttr’s worker. `scripts/generate-wiki-previews.py` reproduces the embedded assets.

## Release audit · 0.0.3.55

The Release build completed with zero warnings and errors. The MCP and extraction regression run passed all 13 tests, including a full-head call over stdio, project reload, PSD export, skin beneath the brows and local underpaint at a fork. The disconnected-remainder test covered both keeping the pieces together and choosing a separated continuation.

The desktop About test verified search, selection, hover preview and return to the selected image. The asset audit matched all 54 tree nodes to embedded PNGs and all 28 documented commands to the MCP registry. The Fill shape desktop test verified anchor selection after insertion, deletion of each primitive and undo. The end-to-end extraction fixture supplied reviewed masks. Live SAM segmentation quality was outside that test.
