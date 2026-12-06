using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Cuttr.App;

internal sealed class LogTerminalWindow : Window
{
    private readonly TextBox output = new()
    {
        IsReadOnly = true, AcceptsReturn = true, AcceptsTab = true, IsUndoEnabled = false,
        FontFamily = new FontFamily("Consolas"), FontSize = 12, TextWrapping = TextWrapping.NoWrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private readonly CheckBox follow = L.With(new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 0, 0, 0) }, "Content", L.Get("AAALg4"));
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly TextBlock location = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0) };
    private long cursor;
    private string? displayedLocation;

    internal LogTerminalWindow()
    {
        LicenseWindowParts.ApplyTheme(this);
        L.Set(this, "Title", L.Get("AAALg1")); Width = 1000; Height = 570; MinWidth = 600; MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new(12) }; Content = root;
        root.SetResourceReference(Panel.BackgroundProperty,"WindowBrush");
        location.SetResourceReference(TextBlock.ForegroundProperty,"MutedBrush");
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 0, 8) };
        void Add(string label, Action action)
        {
            var button = L.With(new Button(), "Content", label);
            button.Click += (_, _) =>
            {
                try { action(); }
                catch (Exception error) { App.LogException(error, "Log terminal"); MessageBox.Show(this, error.Message, Title); }
            };
            actions.Children.Add(button);
        }
        Add(L.Get("AAALg2"), () => Clipboard.SetText(output.SelectedText.Length > 0 ? output.SelectedText : output.Text));
        Add(L.Get("AAALg3"), SaveLog);
        Add(L.Get("AAALg5"), () => { cursor = AppLog.ReadAfter(cursor).Cursor; output.Clear(); });
        actions.Children.Add(follow);
        DockPanel.SetDock(actions, Dock.Top); root.Children.Add(actions);
        DockPanel.SetDock(location, Dock.Bottom); root.Children.Add(location); root.Children.Add(output);
        refresh.Tick += (_, _) => RefreshLog();
        Loaded += (_, _) => { RefreshLog(); refresh.Start(); };
        Closed += (_, _) => refresh.Stop();
    }

    internal void RefreshLog()
    {
        var next = AppLog.ReadAfter(cursor); cursor = next.Cursor;
        if (next.Text.Length > 0)
        {
            var offset = output.VerticalOffset;
            output.AppendText(next.Text);
            // Bound the live view; the file retains the entire session.
            if (output.Text.Length > 500000)
            {
                var start = output.Text.IndexOf('\n', output.Text.Length - 400000);
                output.Text = output.Text[(start + 1)..];
            }
            if (follow.IsChecked == true) output.ScrollToEnd(); else output.ScrollToVerticalOffset(offset);
        }
        var currentLocation=AppLog.FileError ?? AppLog.FilePath;
        if(displayedLocation!=currentLocation)
        {
            displayedLocation=currentLocation;
            L.Set(location, "Text", AppLog.FileError is {} error
                ? L.Format("AAALg7", error) : L.Format("AAALg6", AppLog.FilePath));
        }
    }

    private void SaveLog()
    {
        var dialog = new SaveFileDialog { FileName = Path.GetFileName(AppLog.FilePath), Filter = L.Get("AAALg8"), DefaultExt = ".log" };
        if (dialog.ShowDialog(this) != true) return;
        AppLog.SaveCopy(dialog.FileName);
    }
}
