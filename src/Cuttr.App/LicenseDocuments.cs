using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Cuttr.App;

public sealed record LicenseDocument(string Id,string Title,string Path,string Text,string Sha256);

public static class LicenseDocuments
{
    public const string SamLicenseId="meta-sam-license-2025-11-19";
    public const string SamLicenseSha256="4dea99bfaa016e21bc860d73f344236bd1e5c4977d1a9a8fd32f822b500ae1be";

    public static LicenseDocument LoadSamLicense()
    {
        var candidates=new[]
        {
            System.IO.Path.Combine(AppContext.BaseDirectory,"licenses","SAM_LICENSE.txt"),
            System.IO.Path.Combine(App.Root,"licenses","SAM_LICENSE.txt")
        }.Distinct(StringComparer.OrdinalIgnoreCase);
        var path=candidates.FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException(L.Get("ELa0Gj"));
        var bytes=File.ReadAllBytes(path);
        var text=new UTF8Encoding(false,true).GetString(bytes);
        var sha256=Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if(!text.StartsWith("SAM License\nLast Updated: November 19, 2025",StringComparison.Ordinal)
            && !text.StartsWith("SAM License\r\nLast Updated: November 19, 2025",StringComparison.Ordinal))
            throw new InvalidDataException(L.Get("EOqbfW"));
        if(sha256!=SamLicenseSha256)
            throw new InvalidDataException(L.Get("BTwFhU"));
        return new(SamLicenseId,"Meta SAM License",path,text,sha256);
    }
}

public static class LicenseAcceptance
{
    private sealed record AcceptanceRecord(string LicenseId,string LicenseSha256,DateTimeOffset AcceptedAtUtc,string AppVersion);
    public static string RecordPath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Cuttr","license-acceptance.json");

    public static bool HasAccepted(LicenseDocument license)
    {
        try
        {
            if(!File.Exists(RecordPath))return false;
            var record=JsonSerializer.Deserialize<AcceptanceRecord>(File.ReadAllText(RecordPath));
            return record?.LicenseId==license.Id
                && string.Equals(record.LicenseSha256,license.Sha256,StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static void Record(LicenseDocument license)
    {
        var directory=System.IO.Path.GetDirectoryName(RecordPath)!;Directory.CreateDirectory(directory);
        var version=WorkingVersion.Number;
        var json=JsonSerializer.Serialize(new AcceptanceRecord(license.Id,license.Sha256,DateTimeOffset.UtcNow,version),new JsonSerializerOptions{WriteIndented=true});
        var temporary=RecordPath+".tmp";File.WriteAllText(temporary,json,new UTF8Encoding(false));File.Move(temporary,RecordPath,true);
    }
}

internal static class LicenseWindowParts
{
    public static void ApplyTheme(Window window)
    {
        window.Background=(Brush)Application.Current.FindResource("WindowBrush");
        window.Foreground=(Brush)Application.Current.FindResource("TextBrush");
        window.SetResourceReference(Control.FontFamilyProperty,SystemFonts.MessageFontFamilyKey);window.FontSize=13;
    }

    public static TextBox LicenseText(LicenseDocument license)=>L.With(new global::System.Windows.Controls.TextBox(){
IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,        FontFamily=new FontFamily("Consolas"),FontSize=12,Padding=new Thickness(12)
    }, "Text", license.Text);

    public static Button Button(string text)
    {
        var button=L.With(new Button{MinWidth=104}, "Content", text);
        L.Set(button, "AutomationName", text);AutomationProperties.SetAutomationId(button,L.InvariantText(text).Replace(" ",""));
        return button;
    }

    public static void OpenLicense(LicenseDocument license)=>Process.Start(new ProcessStartInfo(license.Path){UseShellExecute=true});
}

public sealed class LicenseAcceptanceWindow : Window
{
    public LicenseAcceptanceWindow(LicenseDocument license)
    {
        LicenseWindowParts.ApplyTheme(this);
        L.Set(this, "Title", L.Get("ApJg4t"));Width=780;Height=720;MinWidth=620;MinHeight=520;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;ShowInTaskbar=true;
        var root=new Grid{Margin=new Thickness(22)};
        root.RowDefinitions.Add(new(){Height=GridLength.Auto});root.RowDefinitions.Add(new(){Height=GridLength.Auto});
        root.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});root.RowDefinitions.Add(new(){Height=GridLength.Auto});root.RowDefinitions.Add(new(){Height=GridLength.Auto});
        var heading=L.With(new TextBlock{FontSize=22,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,10)}, "Text", L.Get("ABJJ7f"));root.Children.Add(heading);
        var explanation=L.With(new TextBlock{TextWrapping=TextWrapping.Wrap,Foreground=(Brush)FindResource("MutedBrush"),Margin=new Thickness(0,0,0,12)}, "Text", L.Get("AUTD0H"));Grid.SetRow(explanation,1);root.Children.Add(explanation);
        var licenseBox=LicenseWindowParts.LicenseText(license);L.Set(licenseBox, "AutomationName", L.Get("D2uTwC"));Grid.SetRow(licenseBox,2);root.Children.Add(licenseBox);
        var accept=L.With(new CheckBox{Margin=new Thickness(0,14,0,10)}, "Content", L.Get("Ap5mek"));L.Set(accept, "AutomationName", L.Get("Agu1Iq"));AutomationProperties.SetAutomationId(accept,"AcceptSamLicense");Grid.SetRow(accept,3);root.Children.Add(accept);
        var actions=new DockPanel{LastChildFill=false};Grid.SetRow(actions,4);root.Children.Add(actions);
        var open=LicenseWindowParts.Button(L.Get("B5FJKa"));open.Click+=(_,_)=>LicenseWindowParts.OpenLicense(license);DockPanel.SetDock(open,Dock.Left);actions.Children.Add(open);
        var continueButton=LicenseWindowParts.Button(L.Get("CEGyd4"));continueButton.IsEnabled=false;continueButton.Click+=(_,_)=>{DialogResult=true;Close();};DockPanel.SetDock(continueButton,Dock.Right);actions.Children.Add(continueButton);
        var decline=LicenseWindowParts.Button(L.Get("C19oRo"));decline.Click+=(_,_)=>{DialogResult=false;Close();};DockPanel.SetDock(decline,Dock.Right);actions.Children.Add(decline);
        accept.Checked+=(_,_)=>continueButton.IsEnabled=true;accept.Unchecked+=(_,_)=>continueButton.IsEnabled=false;
        L.Set(this, "Content", root);
    }
}

public sealed class AboutWindow : Window
{
    internal static string PromptList()
    {
        using var stream=typeof(AboutWindow).Assembly.GetManifestResourceStream("Cuttr.FaceExtractHelp")!;
        using var reader=new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public AboutWindow(LicenseDocument license, bool showHistory = false)
    {
        LicenseWindowParts.ApplyTheme(this);
        L.Set(this, "Title", L.Get("D6TRml"));Width=Math.Min(960,SystemParameters.WorkArea.Width);Height=Math.Min(760,SystemParameters.WorkArea.Height);MinWidth=580;MinHeight=480;WindowStartupLocation=WindowStartupLocation.CenterOwner;ShowInTaskbar=false;
        var root=new Grid{Margin=new Thickness(22)};root.RowDefinitions.Add(new(){Height=GridLength.Auto});root.RowDefinitions.Add(new(){Height=GridLength.Auto});root.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});root.RowDefinitions.Add(new(){Height=GridLength.Auto});root.RowDefinitions.Add(new(){Height=GridLength.Auto});
        var version=WorkingVersion.Number;
        var heading=L.With(new TextBlock{FontSize=26,FontWeight=FontWeights.Bold}, "Text", "Cuttr");root.Children.Add(heading);
        var summary=L.With(new TextBlock{TextWrapping=TextWrapping.Wrap,Foreground=(Brush)FindResource("MutedBrush"),Margin=new Thickness(0,8,0,14)}, "Text", L.Format("BxUf1e", version));Grid.SetRow(summary,1);root.Children.Add(summary);
        var licenseBox=LicenseWindowParts.LicenseText(license);L.Set(licenseBox, "AutomationName", L.Get("D2uTwC"));
        var tabs=new TabControl();Grid.SetRow(tabs,2);root.Children.Add(tabs);
        TabItem Page(string title,UIElement content)
        {
            var tab=new TabItem{Header=title,Content=content,Padding=new(8)};
            tabs.Items.Add(tab);return tab;
        }
        Page(L.Get("WkHome"),new CommandWiki());
        var prompts=LicenseWindowParts.LicenseText(license);prompts.Text=PromptList();prompts.FontFamily=FontFamily;
        L.Set(prompts,"AutomationName",L.Get("AxPrmt"));Page(L.Get("AxPrmt"),prompts);
        var history=LicenseWindowParts.LicenseText(license);history.Text=WorkingVersion.DisplayHistory;
        history.FontFamily=FontFamily;history.FontSize=14;L.Set(history,"AutomationName",L.Get("AVerLg"));
        var historyPage=Page(L.Get("AVerLg"),history);
        var licensePage=Page(license.Title,licenseBox);
        var actions=new DockPanel{Margin=new Thickness(0,12,0,0),LastChildFill=false};Grid.SetRow(actions,4);root.Children.Add(actions);
        var hash=L.With(new TextBlock{FontFamily=new FontFamily("Consolas"),FontSize=10,Foreground=(Brush)FindResource("MutedBrush"),VerticalAlignment=VerticalAlignment.Center}, "Text", L.Format("BZiEki", license.Sha256));Grid.SetRow(hash,3);root.Children.Add(hash);
        var close=LicenseWindowParts.Button(L.Get("CErxrx"));close.Click+=(_,_)=>Close();DockPanel.SetDock(close,Dock.Right);actions.Children.Add(close);
        var open=LicenseWindowParts.Button(L.Get("B5FJKa"));open.Click+=(_,_)=>LicenseWindowParts.OpenLicense(license);DockPanel.SetDock(open,Dock.Right);actions.Children.Add(open);
        void SelectPage()
        {
            bool log=tabs.SelectedItem==historyPage;
            L.Set(this,"Title",L.Get(log?"AVerLg":"D6TRml"));
            L.Set(summary,"Text",tabs.SelectedItem==licensePage?L.Format("BxUf1e",version):WorkingVersion.Identity);
            hash.Visibility=open.Visibility=tabs.SelectedItem==licensePage?Visibility.Visible:Visibility.Collapsed;
        }
        tabs.SelectionChanged+=(_,e)=>{if(e.OriginalSource==tabs)SelectPage();};
        tabs.SelectedIndex=showHistory?2:0;SelectPage();
        L.Set(this, "Content", root);
    }
}
