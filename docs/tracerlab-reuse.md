# TracerLab reuse

Cuttr reuses the C# / WPF approach of the local TracerLab project.

The following code was copied from `C:/projects/TracerLab/tracerlab` with its
namespace changed from `TracerLab.Core` to `Cuttr.App`:

- `src/TracerLab.Core/Geometry/PointD.cs`
- `src/TracerLab.Core/Geometry/SizeD.cs`
- `src/TracerLab.Core/Geometry/RectD.cs`
- `src/TracerLab.Core/Viewport/ViewportState.cs`

`NodeCanvas.CreateCurve` was adapted directly from
`src/TracerLab.App/Controls/LayerConnectionCanvas.cs`. It retains the same
Bezier noodle construction, including connections that run backwards.

The surrounding graph was adapted for Cuttr's two node types: immutable source
layer nodes and editable, expandable prompt-list nodes. TracerLab's art/latent
processing providers, tracing algorithms, and localization dependencies are not
required by this graph. The top workspace tabs, right layer panel, cursor-anchored
zoom, node dragging, and connection editing follow the original interaction model.
