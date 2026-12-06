using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Cuttr.App;

public partial class MainWindow
{
    private readonly Popup exportSettingsPopup = new()
        {Placement=PlacementMode.Bottom,StaysOpen=true,AllowsTransparency=true,PopupAnimation=PopupAnimation.Fade};
    private readonly CheckBox exportWithMask = new() {Margin=new(0,2,0,8)};
    private readonly TextBox maskRing = new() {Width=74,MaxLength=4,Padding=new(7,4,7,4),VerticalContentAlignment=VerticalAlignment.Center};
    private readonly TextBlock maskRingValidation = new() {Visibility=Visibility.Collapsed,TextWrapping=TextWrapping.Wrap};
    private Button exportSettingsButton = null!;
    private bool refreshingExportSettings;

    private static bool TryMaskRing(string text,out int value) =>
        int.TryParse(text,NumberStyles.Integer,CultureInfo.CurrentCulture,out value) && value>=100 && value<=4096;
    private bool ExportSettingsValid => document==null || document.ExportWithMask==false || TryMaskRing(maskRing.Text,out _);
    private bool ProjectSettingsValid => MaskFieldsValid && ExportSettingsValid;

    private Button BuildExportSettings()
    {
        var button=new Button{Content=Controls.SheetIcon.For("mask"),FontSize=17,Width=38,Padding=new(0),Foreground=B("MutedBrush")};
        L.Set(button,"ToolTip",L.Get("ExpS01"));Identify(button,L.Get("ExpS01"));

        var content=new StackPanel();
        var title=Text(L.Get("ExpS01"),14);title.FontWeight=FontWeights.SemiBold;title.Margin=new(0,0,0,12);content.Children.Add(title);
        var maskRow=new DockPanel{LastChildFill=true};
        var maskHelp=HelpIcon(L.Get("ExpS03"));DockPanel.SetDock(maskHelp,Dock.Right);maskRow.Children.Add(maskHelp);
        L.Set(exportWithMask,"Content",L.Get("ExpS02"));L.Set(exportWithMask,"ToolTip",L.Get("ExpS03"));
        Identify(exportWithMask,L.Get("ExpS02"));maskRow.Children.Add(exportWithMask);content.Children.Add(maskRow);
        var ringRow=new Grid{Margin=new(0,0,0,8)};
        ringRow.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        ringRow.ColumnDefinitions.Add(new(){Width=GridLength.Auto});ringRow.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var ringLabel=Text(L.Get("ExpS04"),12,"MutedBrush");ringLabel.VerticalAlignment=VerticalAlignment.Center;ringRow.Children.Add(ringLabel);
        var ringHelp=HelpIcon(L.Get("ExpS05"));ringHelp.Margin=new(4,0,0,0);Grid.SetColumn(ringHelp,1);ringRow.Children.Add(ringHelp);
        maskRing.Margin=new(12,0,0,0);L.Set(maskRing,"ToolTip",L.Get("ExpS05"));Identify(maskRing,L.Get("ExpS04"));
        Grid.SetColumn(maskRing,2);ringRow.Children.Add(maskRing);content.Children.Add(ringRow);
        maskRingValidation.Foreground=B("WarningBrush");maskRingValidation.Margin=new(0,-3,0,6);
        L.Set(maskRingValidation,"Text",L.Get("ExpS06"));content.Children.Add(maskRingValidation);

        exportSettingsPopup.PlacementTarget=button;exportSettingsPopup.VerticalOffset=4;
        var surface=new Border{Width=350,Padding=new(16,14,16,8),BorderThickness=new(1),
            Background=B("PanelBrush"),BorderBrush=B("BorderBrush"),Child=content};
        surface.PreviewKeyDown+=(_,e)=>
        {
            if(e.Key!=Key.Escape)return;
            exportSettingsPopup.IsOpen=false;button.Focus();e.Handled=true;
        };
        exportSettingsPopup.Child=surface;
        exportSettingsPopup.Opened+=(_,_)=>RefreshExportSettings();
        button.Click+=(_,_)=>exportSettingsPopup.IsOpen=!exportSettingsPopup.IsOpen;
        exportWithMask.Click+=(_,_)=>
        {
            if(refreshingExportSettings || document==null || busy)return;
            var enabled=exportWithMask.IsChecked==true;
            if(document.ExportWithMask!=enabled){document.ExportWithMask=enabled;MarkEdited(false,"export-mask");}
            UpdateExportSettingsState();UpdateControls();
        };
        maskRing.TextChanged+=(_,_)=>
        {
            if(refreshingExportSettings || document==null || busy || !document.ExportWithMask)return;
            if(TryMaskRing(maskRing.Text,out var ring) && document.MaskRing!=ring)
            {document.MaskRing=ring;MarkEdited(false,"mask-ring");}
            else UpdateControls();
        };
        maskRing.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Enter && Keyboard.Modifiers==ModifierKeys.None){Keyboard.ClearFocus();e.Handled=true;}};
        RefreshExportSettings();return button;
    }

    private void RefreshExportSettings()
    {
        refreshingExportSettings=true;
        exportWithMask.IsChecked=document?.ExportWithMask??true;
        L.Set(maskRing,"Text",(document?.MaskRing??100).ToString(CultureInfo.CurrentCulture));
        refreshingExportSettings=false;UpdateExportSettingsState();
    }

    private void UpdateExportSettingsState()
    {
        bool enabled=document?.ExportWithMask==true;
        exportWithMask.IsEnabled=document!=null && !busy;
        maskRing.IsEnabled=document!=null && !busy && enabled;
        bool valid=!enabled || TryMaskRing(maskRing.Text,out _);
        maskRing.BorderBrush=B(valid?"BorderBrush":"WarningBrush");
        maskRingValidation.Visibility=valid?Visibility.Collapsed:Visibility.Visible;
    }
}
