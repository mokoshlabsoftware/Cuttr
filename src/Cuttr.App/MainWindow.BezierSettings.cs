using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Cuttr.App;

public partial class MainWindow
{
    private readonly Popup bezierCurveSettingsPopup = new()
        {Placement=PlacementMode.Bottom,StaysOpen=true,AllowsTransparency=true,PopupAnimation=PopupAnimation.Fade};
    private Button bezierCurveSettingsButton = null!;

    private Button BuildBezierCurveSettings()
    {
        var button=new Button{Content=Controls.SheetIcon.For("curve"),FontSize=20,Width=38,Padding=new(0),Foreground=B("MutedBrush")};
        L.Set(button,"ToolTip",L.Get("BCrv01"));Identify(button,L.Get("BCrv01"));
        bezierCurveSettingsPopup.PlacementTarget=button;bezierCurveSettingsPopup.VerticalOffset=4;
        button.Click+=(_,_)=>
        {
            if(bezierCurveSettingsPopup.IsOpen){bezierCurveSettingsPopup.IsOpen=false;return;}
            bezierCurveSettingsPopup.Child=BuildGlobalBezierOptions();
            bezierCurveSettingsPopup.IsOpen=true;
        };
        return button;
    }

    private Border BuildGlobalBezierOptions()
    {
        var content=new StackPanel();
        var title=Text(L.Get("BCrv01"),14);title.FontWeight=FontWeights.SemiBold;title.Margin=new(0,0,0,12);content.Children.Add(title);
        var resolution=new ComboBox{MinWidth=150};
        foreach(var option in SamResolutions)
            resolution.Items.Add(L.With(new ComboBoxItem{Tag=option.Value},"Content",L.Format("SResIt",option.Value,L.Get(option.Label))));
        resolution.SelectedItem=resolution.Items.OfType<ComboBoxItem>().FirstOrDefault(item=>(int)item.Tag==(document?.SamResolution??1008));
        AddBezierOptionRow(content,L.Get("SResNm"),resolution,L.Get("SResTp"));
        var tolerance=new TextBox{Text=(document?.CurveTolerance??1).ToString(CultureInfo.InvariantCulture),Width=92};
        AddBezierOptionRow(content,L.Get("BCrv02"),tolerance,L.Get("BCrv03"));
        var span=new TextBox{Text=(document?.CurveMaxSpan??64).ToString(CultureInfo.InvariantCulture),Width=92};
        AddBezierOptionRow(content,L.Get("AB2OFi"),span,L.Get("BCrv11"));
        var split=L.With(new CheckBox{IsChecked=document?.SplitIslands??true,Margin=new(0,2,0,10)},"Content",L.Get("EpUByS"));
        L.Set(split,"ToolTip",L.Get("AiJVDw"));content.Children.Add(split);
        var apply=Button(L.Get("BCrv04"),()=>
        {
            if(document==null || busy)return;
            if(!TryBezierOptions(tolerance.Text,span.Text,out var error,out var window))return;
            if(resolution.SelectedItem is not ComboBoxItem{Tag:int sam})return;
            bool changed=document.SamResolution!=sam || document.CurveTolerance!=error || document.CurveMaxSpan!=window || document.SplitIslands!=(split.IsChecked==true);
            if(!changed){bezierCurveSettingsPopup.IsOpen=false;return;}
            document.SamResolution=sam;document.CurveTolerance=error;document.CurveMaxSpan=window;document.SplitIslands=split.IsChecked==true;
            MarkEdited(true);RefreshLayerPrompts();RefreshList();RefreshInspector();UpdateControls();
            L.Set(status,"Text",L.Get("BCrv09"));bezierCurveSettingsPopup.IsOpen=false;
        },L.Get("BCrv12"));
        apply.IsEnabled=document!=null && !busy;content.Children.Add(apply);
        content.Children.Add(HelpIcon(L.Get("BCrv13")));
        return new Border{Width=390,Padding=new(16,14,16,10),BorderThickness=new(1),
            Background=B("PanelBrush"),BorderBrush=B("BorderBrush"),Child=content};
    }

    private void AddBezierOptionRow(Panel panel,string label,Control control,string tooltip)
    {
        var row=new Grid{Margin=new(0,0,0,8)};
        row.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var text=Text(label,12,"MutedBrush");text.VerticalAlignment=VerticalAlignment.Center;L.Set(text,"ToolTip",tooltip);row.Children.Add(text);
        control.Margin=new(12,0,0,0);L.Set(control,"ToolTip",tooltip);Grid.SetColumn(control,1);row.Children.Add(control);panel.Children.Add(row);
    }

    private bool TryBezierOptions(string toleranceText,string spanText,out double tolerance,out int span)
    {
        span=0;
        bool valid=(double.TryParse(toleranceText,NumberStyles.Float,CultureInfo.CurrentCulture,out tolerance) ||
                    double.TryParse(toleranceText,NumberStyles.Float,CultureInfo.InvariantCulture,out tolerance)) &&
            double.IsFinite(tolerance) && tolerance>=.1 && tolerance<=8 &&
            int.TryParse(spanText,NumberStyles.Integer,CultureInfo.InvariantCulture,out span) && span>=8 && span<=256;
        if(!valid)L.Set(status,"Text",L.Get("CU0l6o"));
        return valid;
    }

    private void MakeBezierOptionsGlobal(int samResolution,double tolerance,int span,bool splitIslands)
    {
        if(document==null || busy)return;
        document.SamResolution=samResolution;document.CurveTolerance=tolerance;document.CurveMaxSpan=span;document.SplitIslands=splitIslands;
        MarkEdited(true);RefreshLayerPrompts();RefreshList();RefreshInspector();UpdateControls();
        L.Set(status,"Text",L.Get("BCrv09"));
    }
}
