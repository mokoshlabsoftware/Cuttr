using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Cuttr.App.Controls;

namespace Cuttr.App;

public partial class MainWindow
{
    public async Task RunPreferencesTest()
    {
        var directory = Path.Combine(App.Artifacts, "preferences-test"); Directory.CreateDirectory(directory);
        var checks = new List<string>();
        void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); checks.Add(label); }
        IEnumerable<DependencyObject> Walk(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            { var child = VisualTreeHelper.GetChild(parent, i); yield return child; foreach (var sub in Walk(child)) yield return sub; }
        }
        void Capture(FrameworkElement view, string name)
        {
            var bitmap = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(view); var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(directory, name + ".png")); png.Save(file);
        }
        PreferencesWindow? prefs = null;
        try
        {
            await Dispatcher.Yield(DispatcherPriority.Render); UpdateLayout();
            Check(Appearance.Keys.Length is >= 10 and <= 12, "Compact palette stays within twelve independent roles");
            Check(Title.Contains(WorkingVersion.Number) && Walk(this).OfType<TextBlock>().Any(label => label.Text == WorkingVersion.Identity),
                "The title bar and native title identify the embedded working version");
            var logo = Walk(this).OfType<SheetIcon>().Single(icon => icon.Kind == "scissors");
            Check(logo.OpacityMask is ImageBrush { ImageSource: CroppedBitmap }, "The title bar renders the scissors from the monochrome icon sheet");
            var tabButton = modeButtons.Values.First(b=>b.IsVisible && b.IsEnabled && b!=modeButtons["Source"]);
            var surface = Walk(tabButton).OfType<InverseSurface>().Single();
            var modeIcon = (SheetIcon)tabButton.Content;
            tabButton.Focus();
            await Task.Delay(260);
            Check(surface.Active && ((SolidColorBrush)surface.Background).Color == ((SolidColorBrush)tabButton.Foreground).Color &&
                ((SolidColorBrush)modeIcon.Background).Color == ((SolidColorBrush)tabButton.Background).Color,
                "Focusing a toolbar action exchanges its fill and its icon colors");
            minimizeWindowButton.Focus();
            await Task.Delay(260);
            Check(!surface.Active && ((SolidColorBrush)surface.Background).Color == ((SolidColorBrush)tabButton.Background).Color,
                "Leaving focus restores the original action colors");
            Check(((SolidColorBrush)((SheetIcon)minimizeWindowButton.Content).Background).Color ==
                ((SolidColorBrush)minimizeWindowButton.Background).Color,
                "The caption icon itself takes the inverted ink color");
            modeButtons["Source"].Focus();
            var outline = LayerIcon("O", "Outline", () => {});
            var boundaries = OverlayButton("regions", "Boundaries", true, () => {});
            var merged = MergedLayerIcon();
            var looseIcon = new Border { Child = SheetIcon.For("help"), Background = B("PanelBrush") };
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var action in new FrameworkElement[] { outline, boundaries, merged, looseIcon }) actions.Children.Add(action);
            var iconList = new ListBox { Width = 120, Height = 50, Background = B("PanelBrush") };
            iconList.Items.Add(new ListBoxItem { Content = actions });
            async Task CheckLayerInk(FrameworkElement control, bool lightInk, string state)
            {
                iconList.Measure(new Size(120, 50)); iconList.Arrange(new Rect(0, 0, 120, 50)); iconList.UpdateLayout();
                await Dispatcher.Yield(DispatcherPriority.Background);
                var icon = Walk(control).OfType<SheetIcon>().Single();
                var bitmap = new RenderTargetBitmap(120, 50, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(iconList);
                var origin = icon.TranslatePoint(new Point(), iconList);
                var area = new Int32Rect((int)origin.X, (int)origin.Y, (int)icon.ActualWidth, (int)icon.ActualHeight);
                var pixels = new byte[area.Width * area.Height * 4];
                bitmap.CopyPixels(area, pixels, area.Width * 4, 0);
                var grays = Enumerable.Range(0, pixels.Length / 4).Select(i => pixels[i * 4]).ToArray();
                static double Luminance(byte gray) => gray <= 10 ? gray / 3294.6 : Math.Pow((gray / 255d + .055) / 1.055, 2.4);
                var fill = grays[0]; // Transparent corner of the atlas tile reveals the actual surface.
                var mark = lightInk ? grays.Max() : grays.Min();
                var contrast = (Luminance(Math.Max(fill, mark)) + .05) / (Luminance(Math.Min(fill, mark)) + .05);
                Check(contrast >= 3,
                    $"{state} {icon.Kind} contrasts with its rendered surface (range {grays.Min()}–{grays.Max()})");
            }
            foreach (bool light in new[] { false, true })
            {
                Appearance.Apply(Appearance.Preset(light));
                await CheckLayerInk(outline, !light, "Resting");
                await CheckLayerInk(boundaries, false, "Selected overlay");
                await CheckLayerInk(merged, !light, "Merged layer");
                await CheckLayerInk(looseIcon, !light, "Outside a button template");
                outline.IsEnabled = false;
                await CheckLayerInk(outline, !light, "Disabled");
                outline.IsEnabled = true;
            }
            var darkOnDark = Appearance.Preset(false);
            darkOnDark["MutedBrush"] = darkOnDark["TextBrush"] = "#202020";
            Appearance.Apply(darkOnDark);
            await CheckLayerInk(outline, true, "Custom dark palette");
            await CheckLayerInk(merged, true, "Custom dark palette");
            var outlineSurface = Walk(outline).OfType<InverseSurface>().Single();
            outline.Foreground = Brushes.DodgerBlue;
            await Dispatcher.Yield(DispatcherPriority.Background);
            Check(((SolidColorBrush)((SheetIcon)outline.Content).Background).Color == Colors.DodgerBlue,
                "The Initial images folder keeps the blue ink channels on a dark panel");
            outline.ClearValue(ForegroundProperty);
            outlineSurface.Active = true;
            await Task.Delay(250);
            await CheckLayerInk(outline, false, "Inverted custom palette");
            outlineSurface.Active = false;
            Appearance.Apply(Appearance.Preset(false));
            // Loading disables lists directly (layers) and through a parent (inspector).
            var loadingLists = new StackPanel();
            var populated = new ListBox { Height = 160 };
            for (int i = 0; i < 30; i++) populated.Items.Add(new ListBoxItem { Content = $"Layer {i}" });
            populated.SelectedIndex = 0;
            var empty = new ListBox { Height = 60 };
            loadingLists.Children.Add(populated); loadingLists.Children.Add(empty);
            var loadingSurface = new Border { Background = B("PanelBrush"), Child = loadingLists, Width = 300, Height = 220 };
            void LayoutLoadingLists()
            {
                loadingSurface.Measure(new Size(300, 220)); loadingSurface.Arrange(new Rect(0, 0, 300, 220)); loadingSurface.UpdateLayout();
            }
            var customPalette = Appearance.Preset(false); customPalette["PanelBrush"] = "#313131";
            foreach (var (palette, name) in new[] { (Appearance.Preset(false), "dark"), (Appearance.Preset(true), "light"), (customPalette, "custom") })
            {
                Appearance.Apply(palette);
                foreach (var state in new[] { "enabled", "disabled-directly", "disabled-parent", "restored" })
                {
                    loadingLists.IsEnabled = state != "disabled-parent";
                    populated.IsEnabled = empty.IsEnabled = state != "disabled-directly";
                    LayoutLoadingLists(); await Dispatcher.Yield(DispatcherPriority.Render);
                    Capture(loadingSurface, $"lists-{name}-{state}");
                    var bitmap = new RenderTargetBitmap(300, 220, 96, 96, PixelFormats.Pbgra32); bitmap.Render(loadingSurface);
                    foreach (var list in new[] { populated, empty })
                    {
                        var point = list.TranslatePoint(new Point(1, 1), loadingSurface);
                        var pixel = new byte[4]; bitmap.CopyPixels(new Int32Rect((int)point.X, (int)point.Y, 1, 1), pixel, 4, 0);
                        var expected = Appearance.Parse(palette["PanelBrush"]);
                        Check(pixel[0] == expected.B && pixel[1] == expected.G && pixel[2] == expected.R && pixel[3] == 255,
                            $"{name} {state}: {(list == empty ? "empty inspector" : "populated layers")} list retains its themed surface");
                    }
                    Check(populated.SelectedIndex == 0, $"{name} {state}: loading preserves list selection");
                }
            }
            var listScroll = Walk(populated).OfType<ScrollViewer>().First();
            Check(listScroll.ScrollableHeight > 0 && listScroll.CanContentScroll, "Themed lists retain content scrolling");
            listScroll.ScrollToEnd(); await Dispatcher.Yield(DispatcherPriority.Background); LayoutLoadingLists();
            Check(listScroll.VerticalOffset > 0, "Themed lists can scroll to the last item");
            Appearance.Apply(Appearance.Preset(false));
            var promptColor = Appearance.Parse(Appearance.Dark[8]);
            var emptyPromptColor = ((SolidColorBrush)B("EmptyPromptBrush")).Color;
            Check(emptyPromptColor.R < promptColor.R && emptyPromptColor.G < promptColor.G && emptyPromptColor.B < promptColor.B,
                "Empty prompt color is a darker shade of the editable prompt color");
            var brush = (SolidColorBrush)B("ControlBrush");
            prefs = new PreferencesWindow { Owner = Shell }; prefs.Show(); prefs.UpdateLayout();
            var fields = Walk(prefs).OfType<TextBox>().ToArray();
            Check(fields.Length == Appearance.Keys.Length, "Preferences exposes every palette role");
            Check(Walk(prefs).OfType<TextBlock>().Any(label=>label.Text=="Prompt tags / outlines"),
                "Preferences names the editable prompt color explicitly");
            fields[2].Text = "#444444";
            Check(brush.Color == Appearance.Parse("#444444") && ReferenceEquals(brush, B("ControlBrush")) && !brush.IsFrozen, "Editing color mutates the existing brush in open controls");
            fields[2].Text = "#224466";
            Check(!Walk(prefs).OfType<Button>().Single(b => Equals(b.Content, "Save & close")).IsEnabled, "Color settings require a grayscale value");
            fields[2].Text = "#bad";
            Check(brush.Color == Appearance.Parse("#444444") && !Walk(prefs).OfType<Button>().Single(b => Equals(b.Content, "Save & close")).IsEnabled, "Invalid color leaves palette intact and disables save");
            fields[2].Text = "#444444";
            var latentField = fields.Single(field => System.Windows.Automation.AutomationProperties.GetName(field) == L.Get("LtClr0"));
            var previousDocument = document;
            try
            {
                const string thumbnail = "latent-test-thumbnail.png";
                Directory.CreateDirectory(worker.DirectoryPath);
                File.Copy(Path.Combine(App.Root, "src", "Cuttr.App", "Assets", "SelectionOutline.png"), worker.Asset(thumbnail), true);
                var layer = new SourceLayer { Id = "latent-test-layer", Name = "Divided layer",
                    IsInitialImage = true, Visible = false, Thumbnail = thumbnail };
                document = new Document { LayerWorkspace = true, Layers = [layer] };
                RefreshList();
                var originalRow = cachedLayerRows[layer].Row;
                layer.IsLatent = true;
                RefreshList();
                var latentRow = cachedLayerRows[layer].Row;
                var labels = ((DockPanel)((Border)latentRow.Content).Child).Children.OfType<StackPanel>().Single();
                var latentTitle = (TextBlock)labels.Children[0];
                Check(!ReferenceEquals(originalRow, latentRow) && labels.Opacity == 1 &&
                    ReferenceEquals(latentTitle.Foreground, B(Appearance.LatentLayerBrush)),
                    "A layer becoming latent while hidden refreshes its row and uses the latent color at full opacity");
                latentField.Text = "#75a4dc";
                Check(((SolidColorBrush)latentTitle.Foreground).Color == Appearance.Parse("#75A4DC"),
                    "A custom RGB value updates the existing latent row live");
                latentField.Text = "#123";
                Check(!Walk(prefs).OfType<Button>().Single(b => Equals(b.Content, "Save & close")).IsEnabled &&
                    ((SolidColorBrush)latentTitle.Foreground).Color == Appearance.Parse("#75A4DC"),
                    "An invalid latent color disables save and leaves the active color intact");
                latentField.Text = "#75a4dc";
            }
            finally { document = previousDocument; RefreshList(); }
            var tabs = Walk(prefs).OfType<TabControl>().Single(); tabs.SelectedIndex = 0; prefs.UpdateLayout();
            var language = Walk(prefs).OfType<ComboBox>().Single(); language.SelectedItem = SupportedLanguages.Resolve("pl-PL");
            await Dispatcher.Yield(DispatcherPriority.DataBind); UpdateLayout(); prefs.UpdateLayout();
            Check(prefs.Title == "Preferencje" && Equals(modeButtons["Nodes"].ToolTip,"Węzły") &&
                modeButtons["Nodes"].Content is Controls.SheetIcon, "Language picker refreshes toolbar labels and preserves mode icons");
            Check(mode == "Source", "Translated mode caption does not alter its protocol identifier");
            Check(System.Windows.Automation.AutomationProperties.GetAutomationId(modeButtons["Nodes"]) == "Nodes", "Automation IDs stay invariant while accessible names translate");
            Check(Walk(this).OfType<TextBlock>().Any(t => t.Text == "Warstwy"), "Template-created floating panel heading updates live");
            var file = (MenuItem)mainMenu.Items[0];
            Check(Equals(file.Header, "_Plik"), "File header uses the selected language");
            busy = true; UpdateControls(); Check(file.IsEnabled, "File stays accessible during processing for live preferences");
            file.IsSubmenuOpen = true;
            await Dispatcher.Yield(DispatcherPriority.Render);
            Check(file.Items.OfType<MenuItem>().Any(m => Equals(m.Header, "Preferencje…")), "File menu created before switching has translated entries");
            Check(file.Items.OfType<MenuItem>().Single(m => Equals(m.Header, "Preferencje…")).IsEnabled && !file.Items.OfType<MenuItem>().First().IsEnabled, "Busy menu enables preferences while guarding document operations");
            L.ChangeLanguage("en-US");
            Check(file.Items.OfType<MenuItem>().Any(m => Equals(m.Header, "Preferences…")), "Already-open File menu refreshes on a second language change");
            file.IsSubmenuOpen = false;
            busy = false; UpdateControls();
            var canvas = new NodeCanvas(); var host = new Window { Owner = Shell, Content = canvas, Width = 1150, Height = 630 }; host.Show();
            var prompt = new PromptList { Name = "Source", Text = "hand\nhair\ncustom user prompt", X = 40, Y = 30 };
            var source = new SourceLayer { Id = "source", Name = "Ready", X = 460, Y = 40, HasPixels = true, Width = 512, Height = 512 };
            var model = new Document { PromptLists = [prompt], Layers = [source], Connections = [new() { PromptListId = prompt.Id, LayerId = source.Id }] };
            canvas.Bind(model); host.UpdateLayout();
            var editor = Walk(canvas).OfType<TextBox>().Single(t => t.AcceptsReturn); editor.Select(3, 4);
            canvas.Select(prompt.Id); canvas.PanBy(25, 12); canvas.ZoomBy(.8);
            int edits = 0; canvas.Edited += _ => edits++;
            var before = Json.Encode(model); var selected = canvas.SelectedNode;
            var originalEditor = editor;
            var statusSample = L.With(new TextBlock(), "Text", L.Format("Ej8ELE", 3));
            var userField = L.With(new TextBox(), "Text", L.Get("CC4nXc")); userField.Text = "my edited name";
            var numericCulture = System.Globalization.CultureInfo.CurrentCulture.Name;
            for (int i = 0; i < 6; i++)
            {
                L.ChangeLanguage(i % 2 == 0 ? "fr-FR" : "pl-PL"); Appearance.Apply(Appearance.Preset(i % 2 == 0));
                await Dispatcher.Yield(DispatcherPriority.Render);
            }
            Check(Json.Encode(model) == before && edits == 0 && canvas.SelectedNode == selected, "Repeated language/theme changes preserve graph, connections, view, selection, and edit history");
            Check(userField.Text == "my edited name" && !System.Windows.Data.BindingOperations.IsDataBound(userField, TextBox.TextProperty), "Translated editor defaults never overwrite subsequent user input");
            Check(System.Globalization.CultureInfo.CurrentCulture.Name == numericCulture, "Language changes preserve the numeric editing culture");
            Check(ReferenceEquals(originalEditor, Walk(canvas).OfType<TextBox>().Single(t => t.AcceptsReturn)) && editor.SelectionStart == 3 && editor.SelectionLength == 4, "Prompt editor instance, text, caret, and selection survive refresh");
            Check(Walk(canvas).OfType<TextBlock>().Any(t => t.Text == "Source") && Walk(canvas).OfType<TextBlock>().Any(t => t.Text == "Ready"), "User names identical to English resources remain unchanged");
            Check(statusSample.Text.StartsWith("3 promptów") && canvas.ContextMenu.Items.OfType<MenuItem>().Any(m => Equals(m.Header, "Nowa lista promptów")), "Formatted text and existing context menus update live");
            var sourceCard = Walk(canvas).OfType<Border>().Single(b => Equals(b.Tag, source.Id));
            Check(Walk(sourceCard).OfType<CheckBox>().Single().Content.Equals("Wytnij tę warstwę"), "Node labels update without rebuilding cards");
            Appearance.Apply(Appearance.Preset(false)); host.UpdateLayout(); Capture(canvas, "nodes-dark-pl");
            Appearance.Apply(Appearance.Preset(true)); await Dispatcher.Yield(DispatcherPriority.Render); Capture(canvas, "nodes-light-pl");
            var imageBrushes = Walk(canvas).OfType<Border>().Select(b => b.Background).OfType<SolidColorBrush>().ToArray();
            Check(imageBrushes.Any(b => b.Color == Appearance.Parse(Appearance.Light[1])), "Existing node cards adopt the light palette");
            host.Close();
            L.ChangeLanguage("en-US"); tabs.SelectedIndex = 1; prefs.UpdateLayout();
            Walk(prefs).OfType<Button>().Single(b => Equals(b.Content, "Light")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.Render); prefs.UpdateLayout(); UpdateLayout(); Capture(prefs,"preferences-light"); Capture(this,"app-light");
            Walk(prefs).OfType<Button>().Single(b => Equals(b.Content, "Dark")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.Render); prefs.UpdateLayout(); Capture(prefs,"preferences-dark");
            Check(((SolidColorBrush)prefs.Background).Color == Appearance.Parse(Appearance.Dark[0]), "Preferences outer surface follows dark theme");
            var colorField = Walk(prefs).OfType<TextBox>().First();
            var fieldImage = new RenderTargetBitmap((int)prefs.ActualWidth, (int)prefs.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            fieldImage.Render(prefs);
            var pixels = new byte[fieldImage.PixelWidth * fieldImage.PixelHeight * 4]; fieldImage.CopyPixels(pixels, fieldImage.PixelWidth * 4, 0);
            var textColor = ((SolidColorBrush)colorField.Foreground).Color;
            var origin = colorField.TranslatePoint(new Point(), prefs);
            int glyphPixels = Enumerable.Range(0, pixels.Length / 4).Count(i => i % fieldImage.PixelWidth > origin.X && i % fieldImage.PixelWidth < origin.X + colorField.ActualWidth && i / fieldImage.PixelWidth > origin.Y && i / fieldImage.PixelWidth < origin.Y + colorField.ActualHeight && pixels[i*4+3] > 200 && Math.Abs(pixels[i*4]-textColor.B) < 15 && Math.Abs(pixels[i*4+1]-textColor.G) < 15 && Math.Abs(pixels[i*4+2]-textColor.R) < 15);
            Check(glyphPixels > 10, "Color hex values render visibly inside compact text fields");
            tabs.SelectedIndex = 2; prefs.UpdateLayout(); await Dispatcher.Yield(DispatcherPriority.Render);
            var outlineField = Walk(prefs).OfType<TextBox>().Single(t => System.Windows.Automation.AutomationProperties.GetName(t) == L.Get("DF28M4"));
            outlineField.Text = "5"; Check(Preferences.Current.RegionOutline == 5, "Regions tab applies a valid outline to preferences");
            outlineField.Text = "999"; Check(!Walk(prefs).OfType<Button>().Single(b => Equals(b.Content, "Save & close")).IsEnabled && Preferences.Current.RegionOutline == 5, "Out-of-range outline disables save and keeps the last valid value");
            outlineField.Text = "3"; Check(Preferences.Current.RegionOutline == 3, "Regions tab accepts another valid outline");
            var islandField = Walk(prefs).OfType<TextBox>().Single(t => System.Windows.Automation.AutomationProperties.GetName(t) == L.Get("CrvPct"));
            islandField.Text = "101";
            Check(!Walk(prefs).OfType<Button>().Single(b => Equals(b.Content, "Save & close")).IsEnabled, "An invalid island cutoff disables Save");
            islandField.Text = "7";
            latentField.Text = "#75a4dc";
            var settings = Path.Combine(directory, "settings.json"); Preferences.Current.Language = "pl-PL"; Preferences.Save(settings);
            var loaded = Preferences.Read(settings);
            Check(loaded.IslandAreaPercent == 7, "Carved island cutoff round-trips through Preferences");
            Check(loaded.Language == "pl-PL" && loaded.Colors.SequenceEqual(Preferences.Current.Colors), "Language and custom palette round-trip through saved preferences");
            Check(loaded.Colors[Appearance.LatentLayerBrush] == "#75A4DC", "The saved latent color preserves its RGB channels");
            Preferences.Current.RegionOutline = 7; Preferences.Save(settings);
            Check(Preferences.Read(settings).RegionOutline == 7, "Region outline preference round-trips through saved preferences");
            File.WriteAllText(settings, "{\"Version\":1,\"Colors\":{\"WindowBrush\":\"#112233\"}}");
            Check(Preferences.Read(settings).Colors["WindowBrush"] == "#202020", "Legacy RGB settings retain their luminance in grayscale");
            Check(Preferences.Read(settings).RegionOutline == 6, "Older preferences without a region outline keep the default 6 px");
            Check(Preferences.Read(settings).Colors[Appearance.LatentLayerBrush] == Appearance.Preset(false)[Appearance.LatentLayerBrush],
                "Older dark palettes receive the dark theme's latent color");
            File.WriteAllText(settings, "{\"Version\":1,\"Colors\":{\"PanelBrush\":\"#FAFAFA\"}}");
            Check(Preferences.Read(settings).Colors[Appearance.LatentLayerBrush] == Appearance.Preset(true)[Appearance.LatentLayerBrush],
                "Older light palettes receive the light theme's latent color");
            File.WriteAllText(settings, "{\"Version\":1,\"Colors\":{\"WindowBrush\":\"#112233\"},\"RegionOutline\":999}");
            Check(Preferences.Read(settings).RegionOutline == Preferences.RegionOutlineMax, "Region outline is clamped to the supported range");
            File.WriteAllText(settings, "{\"Version\":1,\"Colors\":{\"WindowBrush\":\"#112233\"},\"RegionOutline\":-5}");
            Check(Preferences.Read(settings).RegionOutline == 0, "Negative region outline clamps to zero");
            Preferences.Current.RegionOutline = 6;
            var horizontal = new ScrollBar { Orientation = Orientation.Horizontal, Width = 200, Height = 12, Maximum = 100, ViewportSize = 20 };
            horizontal.Style = (Style)Application.Current.FindResource(typeof(ScrollBar)); horizontal.ApplyTemplate();
            Check(((RepeatButton)horizontal.Template.FindName("PageBefore", horizontal)).Command == ScrollBar.PageLeftCommand && ((RepeatButton)horizontal.Template.FindName("PageAfter", horizontal)).Command == ScrollBar.PageRightCommand, "Horizontal scrollbar pages horizontally with the shared theme");
            File.WriteAllText(settings, "{invalid");
            bool rejected = false; try { Preferences.Read(settings); } catch (System.Text.Json.JsonException) { rejected = true; }
            Check(rejected, "Malformed settings are rejected without applying a partial palette");
            foreach(var invalid in new[]{"{}", "{\"Version\":1,\"Colors\":{}}", "{\"Version\":99,\"Colors\":{\"WindowBrush\":\"#112233\"}}"})
            {
                File.WriteAllText(settings,invalid); rejected=false;
                try { Preferences.Read(settings); } catch (InvalidDataException) { rejected=true; }
                Check(rejected,"Unrelated, empty, and future-version JSON cannot silently reset the palette: "+invalid);
            }
            var english = L.Get("CSf1g6"); L.ChangeLanguage("not-a-culture"); Check(L.Language.CultureName == "en-US", "Unsupported languages fall back safely");
            Check(L.Get("AAAAAA").Contains("AAAAAA"), "Missing IDs are visible diagnostics");
            prefs.Close(); prefs = null;
            var baselineColors = new Dictionary<string,string>(Preferences.Current.Colors);
            var baselineLanguage = Preferences.Current.Language;
            prefs = new PreferencesWindow { Owner = Shell }; prefs.Show(); prefs.UpdateLayout();
            var cancelledField = Walk(prefs).OfType<TextBox>().First(); cancelledField.Text = "#123456";
            Walk(prefs).OfType<Button>().Single(b => Equals(b.Content, "Cancel")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(Preferences.Current.Colors.SequenceEqual(baselineColors) && Preferences.Current.Language == baselineLanguage, "Cancel restores the opening palette and language without saving"); prefs = null;
            File.WriteAllText(Path.Combine(directory,"report.json"),Json.Encode(new { status="passed",checks }));
        }
        catch (Exception error) { File.WriteAllText(Path.Combine(directory,"report.json"),Json.Encode(new { status="failed",checks,error=error.ToString() })); }
        finally { if (prefs != null) prefs.Close(); dirty=false; closingApproved=true; Application.Current.Shutdown(); }
    }
}

