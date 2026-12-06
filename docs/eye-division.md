# Eye division

Select the active face or head. Choose **Layers → Eye division…** and open the registered eye-map PNG. For the Goblin girl example, open `example/fringemain/goblin girl.cuttr`, select `HeadNew`, and choose the adjacent `goblin girl.eyes.png`. The MCP command `divide_eyes` accepts the same map and saves a new project.

The first cut produces **Eyes** and **head no eyes**. Eye division then separates the eyes into **EYE_L** (image-left) and **EYE_R** (image-right). Each folder contains six independently editable layers. From back to front these are `sclera`, `retina` (colored iris), `pupil`, `glint` (reflections), `eyelash_down`, and `eyelash_up`. The face remainder sits above both folders and covers the reconstructed irises outside the openings. Isolate either sclera or retina to inspect and edit its own full fill shape. The latent Eyes layer retains the source evidence.

## Preparing an eye map

Locate the eyes with SAM 3, then inspect both in a native-resolution snapshot of the selected layer. Assign each painted pixel to one part. Follow each upper lash through the corner and preserve every spike, gap, and disconnected lower stroke. Keep the brows and skin in the background. Sample each reflection individually.

Use an 8-bit RGB PNG with these red-channel values.

| Paint | Red value |
| --- | ---: |
| Background | 0 |
| Sclera | 32 |
| Retina | 64 |
| Pupil | 96 |
| Glint | 128 |
| Lower lashes | 160 |
| Upper lashes | 192 |

Set green to 255 throughout each complete eye opening, including the area behind the iris. Set blue to 255 throughout each complete iris disk, including the area behind the pupil, glints and lids. Set the rest of each channel to zero. Fit each iris to its own exposed arcs. Both fill shape channels can overlap, while each visible pixel has a single red label.

Use the selected layer size or the document canvas size. For a native crop, put its canvas origin in the PNG text field `cuttr.eye.origin` as `x,y`. The optional `cuttr.eye.layer` field binds the map to a persistent layer ID. Layer renames preserve that binding.

**Help → List editing commands** prints the operation list in Cuttr's log terminal. MCP exposes the same list through `help`. From the repository root, run `.\.venv\Scripts\python.exe backend\mask_mcp.py help` to print it in a shell.
