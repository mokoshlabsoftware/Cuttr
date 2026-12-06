using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Cuttr.App;

internal sealed record ExtractionExample(string Key,string Title,string Caption,List<ExtractionExample> Children);

internal sealed class ExtractionTree : Grid
{
    private static readonly Lazy<ExtractionExample> Example=new(()=>{
        using var stream=typeof(ExtractionTree).Assembly.GetManifestResourceStream("Cuttr.ExtractionTree")!;
        return JsonSerializer.Deserialize<ExtractionExample>(stream,new JsonSerializerOptions{PropertyNameCaseInsensitive=true})!;
    });
    private readonly Image image=new(){Stretch=Stretch.Uniform,Margin=new(8),Height=140};
    private readonly TextBlock name=new(){FontWeight=FontWeights.SemiBold,FontSize=15,TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock description=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,4,0,0)};
    private readonly TreeView tree=new(){MaxHeight=255,MinHeight=120,BorderThickness=new(0)};
    private ExtractionExample? showing;

    internal ExtractionTree(string key)
    {
        var root=Example.Value;
        if(key!=root.Key)root=root.Children.Single(n=>n.Key==key);
        var label=L.Get("WkTree");
        AutomationProperties.SetName(tree,label);
        tree.SetResourceReference(BackgroundProperty,"PanelBrush");
        tree.ToolTip=L.Get("WkHint");
        var heading=new TextBlock{Text=label,FontWeight=FontWeights.SemiBold,Margin=new(0,0,0,6)};
        RowDefinitions.Add(new(){Height=GridLength.Auto});
        RowDefinitions.Add(new(){Height=GridLength.Auto});
        ColumnDefinitions.Add(new(){Width=new(0.9,GridUnitType.Star)});
        ColumnDefinitions.Add(new(){Width=new(1.1,GridUnitType.Star)});
        SetColumnSpan(heading,2);Children.Add(heading);
        SetRow(tree,1);Children.Add(tree);
        var panel=new StackPanel{Margin=new(10,4,10,8)};
        panel.Children.Add(image);panel.Children.Add(name);panel.Children.Add(description);
        var preview=new Border{Child=panel,BorderThickness=new(1),Margin=new(6,0,0,0)};
        preview.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
        preview.SetResourceReference(Border.BackgroundProperty,"PanelBrush");
        SetRow(preview,1);SetColumn(preview,1);Children.Add(preview);
        TreeViewItem Branch(ExtractionExample item)
        {
            var row=new TreeViewItem{Header=item.Title,Tag=item,Style=(Style)FindResource("WikiBranch")};
            foreach(var child in item.Children)row.Items.Add(Branch(child));
            return row;
        }
        var top=Branch(root);
        tree.Items.Add(top);top.IsExpanded=true;
        if(key=="head")
            foreach(var child in top.Items.OfType<TreeViewItem>())child.IsExpanded=true;
        tree.SelectedItemChanged+=(_,e)=>{if(e.NewValue is TreeViewItem {Tag:ExtractionExample item})Show(item);};
        tree.PreviewMouseMove+=(_,e)=>{
            if(e.OriginalSource is DependencyObject hit &&
               ItemsControl.ContainerFromElement(null,hit) is TreeViewItem {Tag:ExtractionExample item})Show(item);
        };
        tree.MouseLeave+=(_,_)=>{if(tree.SelectedItem is TreeViewItem {Tag:ExtractionExample item})Show(item);};
        tree.GotKeyboardFocus+=(_,e)=>{
            if(e.NewFocus is TreeViewItem {Tag:ExtractionExample item})Show(item);
        };
        top.IsSelected=true;Show(root);
    }

    private void Show(ExtractionExample item)
    {
        if(showing==item)return;
        var uri=new Uri($"pack://application:,,,/Cuttr.App;component/Assets/CommandWiki/{item.Key}.png");
        image.Source=new BitmapImage(uri);
        name.Text=item.Title;description.Text=item.Caption;
        AutomationProperties.SetName(image,item.Title+" · "+item.Caption);
        showing=item;
    }
}
