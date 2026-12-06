using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Cuttr.App;

public partial class MainWindow
{
    private readonly TextBox maskOutline = new() { Width=66, Padding=new(7,4,7,4), VerticalContentAlignment=VerticalAlignment.Center };
    private readonly TextBox maskFeather = new() { Width=66, Padding=new(7,4,7,4), VerticalContentAlignment=VerticalAlignment.Center };
    private readonly TextBox artifactThreshold = new() { Width=74, Padding=new(7,4,7,4), Margin=new(0,0,12,0), VerticalContentAlignment=VerticalAlignment.Center };
    private readonly TextBox minIslandAlpha = new() { Width=74, Padding=new(7,4,7,4), Margin=new(0,0,12,0), VerticalContentAlignment=VerticalAlignment.Center };
    private readonly TextBox regionOutline = new() { Width=74, MaxLength=2, Padding=new(7,4,7,4), VerticalContentAlignment=VerticalAlignment.Center };
    private readonly CheckBox capHoles = new() { Margin=new(0,2,0,8) };
    private readonly TextBlock regionOutlineValidation = new() { Visibility=Visibility.Collapsed, TextWrapping=TextWrapping.Wrap };
    private readonly CheckBox maskOverride = L.With(new global::System.Windows.Controls.CheckBox(){ Margin=new(18,0,12,0) }, "Content", L.Get("AFxEC9"));
    private readonly TextBlock maskScope = new() { VerticalAlignment=VerticalAlignment.Center, TextTrimming=TextTrimming.CharacterEllipsis };
    private readonly Popup regionAcquisitionPopup = new() { Placement=PlacementMode.Bottom, StaysOpen=true, AllowsTransparency=true, PopupAnimation=PopupAnimation.Fade };
    private Button regionAcquisitionButton = null!;
    private readonly StackPanel legacyMaskOptions = new();
    private bool refreshingMaskSettings, refreshingRegionOutline;

    private CutLayer? SelectedMaskCut => mode=="Output" && selectedFolderId==null
        ? document?.Results.FirstOrDefault(r=>r.Id==selectedOutputId && r.Status=="Ready" && !r.IsUnlabeled) : null;
    private MaskAdjustment? SelectedMaskAdjustment => SelectedMaskCut is {} cut
        ? document?.MaskAdjustments.FirstOrDefault(s=>s.CutId==cut.Id) ?? document?.MaskAdjustments.FirstOrDefault(s=>s.CutId==null && s.LayerId==cut.LayerId && s.Prompt.Equals(cut.Prompt,StringComparison.OrdinalIgnoreCase)) : null;
    private static bool TryRadius(string text,out double value) =>
        (double.TryParse(text,NumberStyles.Float,CultureInfo.CurrentCulture,out value) ||
         double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out value)) && double.IsFinite(value) && value>=0 && value<=256;
    private static bool TryArtifactThreshold(string text,out int value) => int.TryParse(text,NumberStyles.Integer,CultureInfo.CurrentCulture,out value) && value>=0 && value<=1000000;
    private static bool TryMinIslandAlpha(string text,out int value) => int.TryParse(text,NumberStyles.Integer,CultureInfo.CurrentCulture,out value) && value>=0 && value<=100;
    private bool MaskFieldsValid => document==null || (TryRadius(maskOutline.Text,out _) && TryRadius(maskFeather.Text,out _) && TryArtifactThreshold(artifactThreshold.Text,out _) && TryMinIslandAlpha(minIslandAlpha.Text,out _) && CollapseFieldsValid);

    private Button BuildRegionAcquisitionSettings()
    {
        var button=new Button { Content=Controls.SheetIcon.For("list"),
            FontSize=16, Width=38, Padding=new(0), Foreground=B("MutedBrush") };
        L.Set(button,"ToolTip",L.Get("RAcQ01"));Identify(button,L.Get("RAcQ01"));

        var content=new StackPanel();
        var title=Text(L.Get("RAcQ01"),14);title.FontWeight=FontWeights.SemiBold;title.Margin=new(0,0,0,12);content.Children.Add(title);
        content.Children.Add(legacyMaskOptions);
        outlinedPreview.Margin=new(0,0,0,10);InitializeOutlinePreview();legacyMaskOptions.Children.Add(outlinedPreview);
        void Row(string label,Control control,string tooltip,Panel? parent=null)
        {
            var row=new Grid { Margin=new(0,0,0,8) };
            row.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            var text=Text(label,12,"MutedBrush");text.VerticalAlignment=VerticalAlignment.Center;L.Set(text,"ToolTip",tooltip);row.Children.Add(text);
            control.Margin=new(12,0,0,0);L.Set(control,"ToolTip",tooltip);Grid.SetColumn(control,1);row.Children.Add(control);(parent??content).Children.Add(row);
        }
        Row(L.Get("CP0IDm"),maskOutline,L.Get("AJByBx"),legacyMaskOptions);
        Row(L.Get("DY33Jd"),maskFeather,L.Get("CYQMp8"),legacyMaskOptions);
        maskOverride.Margin=new(0,2,0,7);legacyMaskOptions.Children.Add(maskOverride);
        maskScope.Foreground=B("MutedBrush");maskScope.Margin=new(0,0,0,10);maskScope.TextWrapping=TextWrapping.Wrap;legacyMaskOptions.Children.Add(maskScope);
        legacyMaskOptions.Children.Add(new Border { Height=1, Margin=new(0,0,0,10), Background=B("BorderBrush") });
        Row(L.Get("A04Xnx"),artifactThreshold,L.Get("DPzNR7"));
        Row(L.Get("MIA4Lb"),minIslandAlpha,L.Get("MIA4Tp"));
        L.Set(capHoles,"Content",L.Get("CapH01"));L.Set(capHoles,"ToolTip",L.Get("CapH02"));content.Children.Add(capHoles);
        content.Children.Add(new Border { Height=1, Margin=new(0,2,0,10), Background=B("BorderBrush") });
        Row(L.Get("RAcQ02"),regionOutline,L.Concat(L.Get("B0ypf0")," ",L.Get("Cn6kHZ")));
        L.Set(regionOutlineValidation,"Text",L.Get("Cn6kHZ"));regionOutlineValidation.Foreground=B("WarningBrush");regionOutlineValidation.Margin=new(0,-3,0,6);content.Children.Add(regionOutlineValidation);

        regionFittingSettings = new StackPanel();BuildCollapseSettings(regionFittingSettings);
        var shell=new Border { Width=370, Padding=new(16,14,16,8), BorderThickness=new(1), Background=B("PanelBrush"), BorderBrush=B("BorderBrush"), Child=new ScrollViewer{Content=content,MaxHeight=650,VerticalScrollBarVisibility=ScrollBarVisibility.Auto} };
        regionAcquisitionPopup.PlacementTarget=button;regionAcquisitionPopup.VerticalOffset=4;regionAcquisitionPopup.Child=shell;
        regionAcquisitionPopup.Opened+=(_,_)=>{RefreshMaskSettings();RefreshRegionOutline();};
        button.Click+=(_,_)=>regionAcquisitionPopup.IsOpen=!regionAcquisitionPopup.IsOpen;

        Identify(artifactThreshold,L.Get("DzuK3z"));
        L.Set(artifactThreshold, "ToolTip", L.Get("DPzNR7"));
        Identify(minIslandAlpha,L.Get("MIA4Id"));
        Identify(capHoles,L.Get("CapH01"));
        Identify(maskOutline,L.Get("BC6yLN"));Identify(maskFeather,L.Get("AyGjqf"));Identify(maskOverride,L.Get("AFxEC9"));
        Identify(regionOutline,L.Get("RAcQ02"));
        L.Set(maskOutline, "ToolTip", L.Get("AJByBx"));
        L.Set(maskFeather, "ToolTip", L.Get("CYQMp8"));
        L.Set(maskOverride, "ToolTip", L.Get("AMOBPp"));
        maskOutline.TextChanged+=(_,_)=>EditMaskSettings();maskFeather.TextChanged+=(_,_)=>EditMaskSettings();
        artifactThreshold.TextChanged+=(_,_)=>
        {
            if(refreshingMaskSettings || document==null || busy)return;
            if(!TryArtifactThreshold(artifactThreshold.Text,out var threshold)){UpdateControls();return;}
            if(document.ArtifactThreshold==threshold){UpdateControls();return;}
            document.ArtifactThreshold=threshold;MarkEdited(true);
            L.Set(status, "Text", L.Get("DizCSm"));
        };
        minIslandAlpha.TextChanged+=(_,_)=>
        {
            if(refreshingMaskSettings || document==null || busy)return;
            if(!TryMinIslandAlpha(minIslandAlpha.Text,out var alpha)){UpdateControls();return;}
            if(document.MinIslandAlpha==alpha){UpdateControls();return;}
            document.MinIslandAlpha=alpha;MarkEdited(true);
            L.Set(status, "Text", L.Get("DizCSm"));
        };
        capHoles.Click+=(_,_)=>
        {
            if(refreshingMaskSettings || document==null || busy)return;
            var value=capHoles.IsChecked==true;
            if(document.CapHoles==value)return;
            document.CapHoles=value;MarkEdited(true);
            L.Set(status,"Text",L.Get("DizCSm"));RefreshList();UpdateCanvasRegions();
        };
        regionOutline.TextChanged+=(_,_)=>EditRegionOutline();
        foreach(var field in new[]{maskOutline,maskFeather,artifactThreshold,minIslandAlpha,regionOutline})
            field.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Enter && Keyboard.Modifiers==ModifierKeys.None){Keyboard.ClearFocus();e.Handled=true;}};
        maskOverride.Click+=(_,_)=>
        {
            if(document==null || busy || SelectedMaskCut is not {} cut)return;
            MaterializePromptAdjustment(cut);
            if(SelectedMaskAdjustment is {} existing)document.MaskAdjustments.Remove(existing);
            if(maskOverride.IsChecked==true)document.MaskAdjustments.Add(new(){CutId=cut.IslandCount>1?cut.Id:null,LayerId=cut.LayerId,Prompt=cut.Prompt,MaskOutline=document.MaskOutline,MaskFeather=document.MaskFeather});
            RefreshMaskSettings();MarkEdited(false);
        };
        RefreshMaskSettings();RefreshRegionOutline();return button;
    }

    private void RefreshRegionOutline()
    {
        refreshingRegionOutline=true;
        L.Set(regionOutline,"Text",Preferences.Current.RegionOutline.ToString(CultureInfo.CurrentCulture));
        refreshingRegionOutline=false;
        regionOutline.BorderBrush=B("BorderBrush");
        regionOutlineValidation.Visibility=Visibility.Collapsed;
    }

    private void EditRegionOutline()
    {
        if(refreshingRegionOutline)return;
        bool valid=int.TryParse(regionOutline.Text,NumberStyles.Integer,CultureInfo.CurrentCulture,out var outline) && outline>=0 && outline<=Preferences.RegionOutlineMax;
        regionOutline.BorderBrush=B(valid?"BorderBrush":"WarningBrush");
        regionOutlineValidation.Visibility=valid?Visibility.Collapsed:Visibility.Visible;
        if(!valid || Preferences.Current.RegionOutline==outline)return;
        Preferences.Current.RegionOutline=outline;
        try {Preferences.Save();}
        catch(Exception error) when(error is System.IO.IOException or UnauthorizedAccessException)
        {L.Set(status,"Text",L.Concat(L.Get("A5qmAp"),error.Message));}
        RefreshList();UpdateCanvasRegions();RefreshInspector();UpdateControls();
    }

    private void RefreshMaskSettings()
    {
        RefreshCollapseSettings();
        refreshingMaskSettings=true;
        var setting=SelectedMaskAdjustment;
        L.Set(maskOutline, "Text", (setting?.MaskOutline??document?.MaskOutline??2).ToString("G",CultureInfo.CurrentCulture));
        L.Set(maskFeather, "Text", (setting?.MaskFeather??document?.MaskFeather??1).ToString("G",CultureInfo.CurrentCulture));
        L.Set(artifactThreshold, "Text", (document?.ArtifactThreshold??100).ToString(CultureInfo.CurrentCulture));
        L.Set(minIslandAlpha, "Text", (document?.MinIslandAlpha??4).ToString("G",CultureInfo.CurrentCulture));
        capHoles.IsChecked=document?.CapHoles??false;
        maskOverride.IsChecked=setting!=null;
        refreshingMaskSettings=false;
        UpdateMaskSettingsState();
    }

    private void UpdateMaskSettingsState()
    {
        UpdateCollapseSettingsState();
        maskOutline.IsEnabled=maskFeather.IsEnabled=artifactThreshold.IsEnabled=minIslandAlpha.IsEnabled=capHoles.IsEnabled=!busy && document!=null;
        maskOverride.IsEnabled=!busy && SelectedMaskCut!=null && MaskFieldsValid;
        bool valid=MaskFieldsValid;
        maskOutline.BorderBrush=B(TryRadius(maskOutline.Text,out _) ? "BorderBrush" : "WarningBrush");
        maskFeather.BorderBrush=B(TryRadius(maskFeather.Text,out _) ? "BorderBrush" : "WarningBrush");
        artifactThreshold.BorderBrush=B(TryArtifactThreshold(artifactThreshold.Text,out _) ? "BorderBrush" : "WarningBrush");
        minIslandAlpha.BorderBrush=B(TryMinIslandAlpha(minIslandAlpha.Text,out _) ? "BorderBrush" : "WarningBrush");
        if(!regionOutline.IsKeyboardFocusWithin && !regionAcquisitionPopup.IsOpen)RefreshRegionOutline();
        maskScope.Foreground=B(valid?"MutedBrush":"WarningBrush");
        L.Set(maskScope, "Text", !TryArtifactThreshold(artifactThreshold.Text,out _)?L.Get("EKgfZx"):!TryMinIslandAlpha(minIslandAlpha.Text,out _)?L.Get("MIA4Rg"):!valid?L.Get("EeDasp"):SelectedMaskAdjustment!=null && SelectedMaskCut is {} cut
            ?$"{cut.LayerName} / {cut.Label}"
            :L.Get("APBNQm"));
        L.Set(maskScope, "ToolTip", L.Concat(maskScope.Text,L.Get("APbwfS")));
    }

    private void EditMaskSettings()
    {
        if(refreshingMaskSettings || document==null || busy)return;
        if(!TryRadius(maskOutline.Text,out var outline) || !TryRadius(maskFeather.Text,out var feather)){UpdateControls();return;}
        if(SelectedMaskAdjustment is {} current)
        {
            if(current.MaskOutline==outline && current.MaskFeather==feather){UpdateControls();return;}
            if(SelectedMaskCut is {} cut)MaterializePromptAdjustment(cut);
            var setting=SelectedMaskAdjustment!;setting.MaskOutline=outline;setting.MaskFeather=feather;
        }
        else
        {if(document.MaskOutline==outline && document.MaskFeather==feather){UpdateControls();return;}document.MaskOutline=outline;document.MaskFeather=feather;}
        MarkEdited(false);
    }

    private void MaterializePromptAdjustment(CutLayer cut)
    {
        if(cut.IslandCount<=1)return;
        // Legacy prompt overrides apply to every island until the user edits
        // one. Copy their values first so sibling settings remain unchanged.
        var legacy=document!.MaskAdjustments.FirstOrDefault(s=>s.CutId==null && s.LayerId==cut.LayerId && s.Prompt.Equals(cut.Prompt,StringComparison.OrdinalIgnoreCase));
        if(legacy==null)return;
        foreach(var sibling in document.Results.Where(r=>r.LayerId==cut.LayerId && r.Prompt.Equals(cut.Prompt,StringComparison.OrdinalIgnoreCase)))
            if(!document.MaskAdjustments.Any(s=>s.CutId==sibling.Id))
                document.MaskAdjustments.Add(new(){CutId=sibling.Id,LayerId=sibling.LayerId,Prompt=sibling.Prompt,MaskOutline=legacy.MaskOutline,MaskFeather=legacy.MaskFeather});
        document.MaskAdjustments.Remove(legacy);
    }
}
