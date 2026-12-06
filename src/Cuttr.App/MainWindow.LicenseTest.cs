using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Cuttr.App;

public partial class MainWindow
{
    public async Task RunLicenseTest()
    {
        var folder=Path.Combine(App.Artifacts, "license-test");Directory.CreateDirectory(folder);
        var report=Path.Combine(folder,"report.json");File.Delete(report);var checks=new List<string>();
        void Check(bool condition,string label){if(!condition)throw new InvalidOperationException(label);checks.Add(label);}
        IEnumerable<DependencyObject> Walk(DependencyObject parent)
        {
            for(var i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            {var child=VisualTreeHelper.GetChild(parent,i);yield return child;foreach(var nested in Walk(child))yield return nested;}
        }
        void Capture(Window window,string name)
        {
            var bitmap=new RenderTargetBitmap((int)window.ActualWidth,(int)window.ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(window);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(Path.Combine(folder,name));encoder.Save(file);
        }
        try
        {
            var license=LicenseDocuments.LoadSamLicense();
            Check(license.Text.StartsWith("SAM License\nLast Updated: November 19, 2025",StringComparison.Ordinal),"Bundled official SAM License loads");
            Check(license.Sha256==LicenseDocuments.SamLicenseSha256,"Bundled license matches approved SHA-256");
            var agreement=new LicenseAcceptanceWindow(license){Owner=Shell};agreement.Show();
            await Dispatcher.Yield(DispatcherPriority.Render);agreement.UpdateLayout();
            var accept=Walk(agreement).OfType<CheckBox>().Single(c=>AutomationProperties.GetAutomationId(c)=="AcceptSamLicense");
            var continueButton=Walk(agreement).OfType<Button>().Single(b=>AutomationProperties.GetAutomationId(b)=="Acceptandcontinue");
            Check(!continueButton.IsEnabled,"Continue is disabled before affirmative acceptance");
            accept.IsChecked=true;
            Check(continueButton.IsEnabled,"Affirmative checkbox enables continue");
            Check(Walk(agreement).OfType<TextBox>().Single().Text==license.Text,"Acceptance window shows complete license text");
            Capture(agreement,"acceptance.png");
            agreement.Close();
            var about=new AboutWindow(license){Owner=Shell};about.Show();
            await Dispatcher.Yield(DispatcherPriority.Render);about.UpdateLayout();
            var tabs=Walk(about).OfType<TabControl>().Single();
            Check(((TabItem)tabs.SelectedItem).Content is CommandWiki,"About opens the offline command wiki");
            Capture(about,"about.png");
            var search=Walk(about).OfType<TextBox>().Single();
            search.Text="full_face_extraction";about.UpdateLayout();
            var topics=Walk(about).OfType<ListBox>().Single();
            Check(topics.Items.Count==1,"Exact MCP command finds its wiki article");
            var tree=Walk(about).OfType<TreeView>().Single();
            var face=(TreeViewItem)tree.Items[0];
            var eyes=face.Items.OfType<TreeViewItem>().Single(i=>Equals(i.Header,"Eyes"));
            eyes.IsExpanded=true;
            var left=(TreeViewItem)eyes.Items[0];left.IsExpanded=true;
            var pupil=left.Items.OfType<TreeViewItem>().Single(i=>Equals(i.Header,"Pupil"));
            pupil.IsSelected=true;about.UpdateLayout();
            var preview=Walk(about).OfType<Image>().Single(i=>AutomationProperties.GetName(i).StartsWith("Pupil"));
            Check(preview.Source is BitmapImage{PixelWidth:>0},"Selecting an eye part displays the embedded artwork");
            var glint=left.Items.OfType<TreeViewItem>().Single(i=>Equals(i.Header,"Glint"));
            glint.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0)
                {RoutedEvent=System.Windows.Input.Mouse.PreviewMouseMoveEvent});
            Check(AutomationProperties.GetName(preview).StartsWith("Glint") && pupil.IsSelected,
                "Hover previews the glint while retaining the selected pupil");
            tree.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0)
                {RoutedEvent=System.Windows.Input.Mouse.MouseLeaveEvent});
            Check(AutomationProperties.GetName(preview).StartsWith("Pupil"),"Leaving the tree restores the pinned preview");
            Capture(about,"face-tree.png");
            tabs.SelectedItem=tabs.Items.OfType<TabItem>().Single(t=>Equals(t.Header,license.Title));
            about.UpdateLayout();
            Check(Walk(about).OfType<TextBox>().Single().Text==license.Text,"About window shows complete license text");
            Check(Walk(about).OfType<TextBlock>().Any(t=>t.Text.Contains(license.Sha256,StringComparison.Ordinal)),"About window shows license SHA-256");
            tabs.SelectedItem=tabs.Items.OfType<TabItem>().Single(t=>Equals(t.Header,L.Get("AVerLg")));
            about.UpdateLayout();
            var history = Walk(about).OfType<TextBox>().Single();
            Check(history.IsReadOnly && history.Text.StartsWith(WorkingVersion.Number) && history.Text.Contains("• "),
                "Help shows the compiled change history, newest first");
            await Dispatcher.Yield(DispatcherPriority.Render); about.UpdateLayout();
            Capture(about,"change-log.png");
            about.Close();
            File.WriteAllText(report,Json.Encode(new{status="passed",checks}));
        }
        catch(Exception error){File.WriteAllText(report,Json.Encode(new{status="failed",checks,error=error.ToString()}));}
        finally{closingApproved=true;Close();}
    }
}
