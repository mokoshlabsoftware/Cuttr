using System.Windows;
using System.Windows.Controls;
using Cuttr.App.Controls;

namespace Cuttr.App;

public partial class MainWindow
{
    private (string LayerId, string VertexId)? pendingWorkspaceEdge;

    private void BuildOutlineEdgeActions(Panel panel, BezierRegion outline)
    {
        var actions = new WrapPanel { Margin = new(0, 6, 0, 0) };
        var selected = imageCanvas.SelectedCurve;
        if (imageCanvas.EditDomain == RegionEditDomain.Curves && selected != null)
        {
            if (selected.SeamId == null)
            {
                var link = Button(L.Get(pendingWorkspaceEdge == null ? "BlyLnk" : "BlyJin"),
                    () => _=LinkSelectedOutlineEdge(outline, selected), L.Get("BlyLhp"));
                link.IsEnabled = !busy && (pendingWorkspaceEdge == null || pendingWorkspaceEdge.Value.LayerId != outline.LayerId);
                actions.Children.Add(link);
            }
            else
            {
                var unlink = Button(L.Get("BlyUnl"), () => _=ApplyOutlineEdgeChange(outline.LayerId, new
                {
                    layerId = outline.LayerId, vertexId = selected.Id, unlink = true
                }));
                unlink.IsEnabled = !busy;
                actions.Children.Add(unlink);
            }
        }
        if (pendingWorkspaceEdge != null)
        {
            actions.Children.Add(Button(L.Get("DooRIY"), () =>
            {
                pendingWorkspaceEdge = null;
                RefreshRegionSelection();
            }));
        }
        actions.Children.Add(HelpIcon(L.Get("BlyLhp")));
        panel.Children.Add(actions);
    }

    private async Task LinkSelectedOutlineEdge(BezierRegion outline, BezierVertex vertex)
    {
        if (busy) return;
        if (pendingWorkspaceEdge is not {} first)
        {
            pendingWorkspaceEdge = (outline.LayerId, vertex.Id);
            RefreshRegionSelection();
            L.Set(status,"Text",L.Get("BlyWai"));
            return;
        }
        if (first.LayerId == outline.LayerId) return;
        await ApplyOutlineEdgeChange(outline.LayerId, new
        {
            layerId = first.LayerId, vertexId = first.VertexId, targetLayerId = outline.LayerId, targetVertexId = vertex.Id
        });
    }

    private async Task ApplyOutlineEdgeChange(string selectionId, object options)
    {
        if (busy || document == null) return;
        await RunBusy(L.Get("BlyRdr"), async token =>
        {
            var updated = await worker.Send<Document>("link_layer_edges", document, token:token, options:options);
            token.ThrowIfCancellationRequested();
            pendingWorkspaceEdge = null;
            document = updated;
            SelectLayerRow(updated.Layers.Single(layer => layer.Id == selectionId));
            graph.Bind(updated);
            MarkEdited(false);
        });
        RefreshList();
        UpdatePreview();
        RefreshInspector();
        if (document!.Layers.FirstOrDefault(layer=>layer.Id==selectionId)?.LayerOutline is {} outline)
            imageCanvas.SelectRegion(outline.Id);
    }
}
