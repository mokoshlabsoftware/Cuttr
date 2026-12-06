using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using Microsoft.Win32;

namespace Cuttr.App;

internal sealed class CommonSettingsWindow : Window
{
    private CommonSettings draft=CommonSettings.Current with {};
    private readonly Dictionary<CommonSettings.Field,TextBox> fields=[];
    private readonly CheckBox interior=new();
    private readonly TextBlock status=new() { TextWrapping=TextWrapping.Wrap, Margin=new(0,8,0,8) };

    internal CommonSettingsWindow()
    {
        LicenseWindowParts.ApplyTheme(this);
        L.Set(this,"Title",L.Get("CmMenu"));
        Width=470; Height=550; MinWidth=400; MinHeight=350;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel { Margin=new(16) }; Content=root;
        var actions=new WrapPanel();
        DockPanel.SetDock(actions,Dock.Bottom);root.Children.Add(actions);
        void Button(string key,Action action)
        {
            var button=new Button { Content=L.Get(key), Padding=new(10,6,10,6) };
            button.Click+=(_,_)=>action();actions.Children.Add(button);
        }
        Button("CmLoad",LoadPreset); Button("CmSave",SavePreset);
        Button("DooRIY",Close); Button("EZDKee",()=>{if(ReadFields())TryFile(()=>{draft.Apply();Close();});});
        DockPanel.SetDock(status,Dock.Bottom);root.Children.Add(status);
        var stack=new StackPanel();root.Children.Add(new ScrollViewer { Content=stack,VerticalScrollBarVisibility=ScrollBarVisibility.Auto });
        foreach(var field in CommonSettings.Fields)
        {
            if(field.Label is "CmOutl" or "CmBlur" or "CmSamp")
            {
                var heading=field.Label switch { "CmOutl"=>"CmCuts", "CmBlur"=>"CmJoin", _=>"CmFill" };
                stack.Children.Add(new TextBlock { Text=L.Get(heading), FontWeight=FontWeights.SemiBold, Margin=new(0,10,0,4) });
            }
            var row=new DockPanel { Margin=new(0,2,0,2) };
            var input=new TextBox { Width=64, MaxLength=7,VerticalContentAlignment=VerticalAlignment.Center };
            AutomationProperties.SetName(input,L.Get(field.Label));
            DockPanel.SetDock(input,Dock.Right);row.Children.Add(input);
            row.Children.Add(new Label { Content=L.Get(field.Label),Target=input });
            fields.Add(field,input);stack.Children.Add(row);
        }
        interior.Content=L.Get("CmIntr");stack.Children.Add(interior);
        ShowFields();
        status.Text=CommonSettings.LoadError;
    }

    private void ShowFields()
    {
        foreach(var (field,input) in fields)input.Text=field.Get(draft).ToString();
        interior.IsChecked=draft.SampleInterior;
    }
    private bool ReadFields()
    {
        foreach(var (field,input) in fields)
        {
            bool fraction=field.Label=="CmOutl";
            var style=System.Globalization.NumberStyles.AllowDecimalPoint;
            if((!double.TryParse(input.Text,style,System.Globalization.CultureInfo.CurrentCulture,out var value) &&
                !double.TryParse(input.Text,style,System.Globalization.CultureInfo.InvariantCulture,out value)) ||
                !double.IsFinite(value) || value<field.Min || value>field.Max || (!fraction && value!=Math.Truncate(value)))
            {
                status.Text=L.Format(fraction?"CmFrac":"CmRang",L.Get(field.Label),field.Min,field.Max);
                input.Focus();input.SelectAll();return false;
            }
            field.Set(draft,value);
        }
        draft.SampleInterior=interior.IsChecked==true;status.Text="";return true;
    }
    private void TryFile(Action action)
    {
        try { action(); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        { status.Text=ex.Message; }
    }
    private void LoadPreset()
    {
        var picker=new OpenFileDialog { Filter=L.Get("CmJson") };
        if(picker.ShowDialog(this)==true)TryFile(()=>{draft=CommonSettings.Read(picker.FileName);ShowFields();status.Text="";});
    }
    private void SavePreset()
    {
        if(!ReadFields())return;
        var picker=new SaveFileDialog { Filter=L.Get("CmJson"),FileName="Cuttr-common-settings.json",DefaultExt=".json" };
        if(picker.ShowDialog(this)==true)TryFile(()=>draft.Write(picker.FileName));
    }
}
