using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Cuttr.App;

internal sealed record WikiArticle(string Title,string Intro,string[][] Diagram,string[][] Sections,string[][] Commands);

internal sealed class CommandWiki : Grid
{
    private readonly StackPanel article=new();
    private readonly ScrollViewer scroll=new(){VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly ListBox contents=new(){HorizontalContentAlignment=HorizontalAlignment.Stretch};
    internal static WikiArticle[] Articles()
    {
        using var stream=typeof(CommandWiki).Assembly.GetManifestResourceStream("Cuttr.CommandWiki")
            ?? throw new InvalidDataException("Missing offline command wiki.");
        return JsonSerializer.Deserialize<WikiArticle[]>(stream,new JsonSerializerOptions{PropertyNameCaseInsensitive=true})!;
    }

    internal CommandWiki()
    {
        ColumnDefinitions.Add(new(){Width=new(186)});
        ColumnDefinitions.Add(new());
        var navigation=new DockPanel{Margin=new(0,0,12,0)};
        var search=new TextBox{Margin=new(0,2,0,8)};
        var label=new Label{Content=L.Get("WkFind"),Target=search,Padding=new(0,0,0,2)};
        label.SetResourceReference(Control.ForegroundProperty,"TextBrush");
        contents.ItemTemplate=(DataTemplate)FindResource("WikiTopic");
        ScrollViewer.SetHorizontalScrollBarVisibility(contents,ScrollBarVisibility.Disabled);
        DockPanel.SetDock(label,Dock.Top);navigation.Children.Add(label);
        DockPanel.SetDock(search,Dock.Top);navigation.Children.Add(search);
        AutomationProperties.SetName(search,L.Get("WkFind"));
        AutomationProperties.SetName(contents,L.Get("WkHome"));
        navigation.Children.Add(contents);Children.Add(navigation);
        scroll.Content=article;scroll.Padding=new(10,0,14,8);SetColumn(scroll,1);Children.Add(scroll);
        var pages=Articles();
        contents.SelectionChanged+=(_,_)=>Show(contents.SelectedItem as WikiArticle);
        void Filter()
        {
            string query=search.Text.Trim();
            bool Matches(string text)=>text.Contains(query,StringComparison.OrdinalIgnoreCase);
            contents.ItemsSource=pages.Where(p=>Matches(p.Title) || Matches(p.Intro) ||
                p.Sections.Concat(p.Commands).Any(row=>row.Any(Matches))).ToList();
            contents.SelectedIndex=contents.Items.Count>0?0:-1;
            if(contents.Items.Count==0)Show(null);
        }
        search.TextChanged+=(_,_)=>Filter();Filter();
    }

    private static TextBlock Line(string value,double size,bool bold=false) => new(){
        Text=value,TextWrapping=TextWrapping.Wrap,FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
        Margin=new(0,0,0,6)};

    private void Show(WikiArticle? page)
    {
        article.Children.Clear();scroll.ScrollToTop();
        if(page==null){article.Children.Add(Line(L.Get("WkNone"),14));return;}
        article.Children.Add(Line(page.Title,24,true));article.Children.Add(Line(page.Intro,14));
        string? example=page.Title switch{"Full head extraction" or "Full head and body extraction"=>"head","Face, eyes and eyebrows"=>"face",
            "Hair and visible forks"=>"hair",_=>null};
        if(example!=null)article.Children.Add(new ExtractionTree(example){Margin=new(0,8,0,12)});
        if(page.Title=="Hair and visible forks")
            article.Children.Add(ForkIllustration());
        var flow=new StackPanel{Margin=new(0,6,0,8)};
        foreach(var path in page.Diagram)
        {
            var row=new Grid{Margin=new(0,0,0,4)};
            for(int i=0;i<path.Length;i++)
            {
                if(i>0)
                {
                    row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
                    var arrow=Line("→",16);arrow.VerticalAlignment=VerticalAlignment.Center;arrow.Margin=new(4,0,4,0);
                    SetColumn(arrow,i*2-1);row.Children.Add(arrow);
                }
                row.ColumnDefinitions.Add(new());
                var name=Line(path[i],13,true);name.Margin=new();name.TextAlignment=TextAlignment.Center;
                var box=new Border{Child=name,Padding=new(4,7,4,7),BorderThickness=new(1)};
                box.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
                box.SetResourceReference(Border.BackgroundProperty,"PanelBrush");
                SetColumn(box,i*2);row.Children.Add(box);
            }
            flow.Children.Add(row);
        }
        article.Children.Add(flow);
        foreach(var section in page.Sections)
        {
            article.Children.Add(Line(section[0],16,true));article.Children.Add(Line(section[1],14));
        }
        if(page.Commands.Length>0)article.Children.Add(Line("MCP",17,true));
        foreach(var command in page.Commands)
        {
            var key=Line(command[0],14,true);key.FontFamily=new FontFamily("Consolas");article.Children.Add(key);
            article.Children.Add(Line(command[1],14));
        }
    }

    private static Viewbox ForkIllustration()
    {
        var canvas=new Canvas{Width=460,Height=88};
        void Path(string data,string ink,double width)
        {
            var line=new System.Windows.Shapes.Path{Data=System.Windows.Media.Geometry.Parse(data),StrokeThickness=width};
            line.SetResourceReference(Shape.StrokeProperty,ink);canvas.Children.Add(line);
        }
        Path("M 12,15 C 51,17 89,19 114,43 C 133,61 154,69 190,69 C 147,59 137,37 109,24 C 76,9 39,8 12,15 Z","TextBrush",2);
        Path("M 80,28 Q 97,51 126,57 Q 99,54 90,36","MutedBrush",2);
        Path("M 81,25 L 92,34 M 121,55 L 160,29 L 187,29","TextBrush",1);
        Path("M 191,70 L 211,70","TextBrush",1);
        void Caption(string value,int x,int y)
        {
            var text=Line(value,14);Canvas.SetLeft(text,x);Canvas.SetTop(text,y);canvas.Children.Add(text);
        }
        Caption(L.Get("WkFork"),194,16);Caption(L.Get("WkTip1"),217,58);
        var view=new Viewbox{Child=canvas,Height=92,StretchDirection=StretchDirection.DownOnly,
            HorizontalAlignment=HorizontalAlignment.Left};
        AutomationProperties.SetName(view,L.Get("WkFork")+" · "+L.Get("WkTip1"));
        return view;
    }
}
