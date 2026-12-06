using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Cuttr.App;

public partial class MainWindow
{
    private WrapPanel BuildPromptListFileActions(PromptList node, Action? commitInput = null, TextBox? input = null)
    {
        var actions = new WrapPanel { Margin = new(0, 4, 0, 8), IsEnabled = !busy && mode != "Output" };
        var load = Button(L.Get("EZhMYq"), () => { commitInput?.Invoke(); LoadPromptList(node.Id); });
        var save = Button(L.Get("CicDca"), () => { commitInput?.Invoke(); SavePromptList(node.Id); });
        foreach (var button in new[] { load, save })
        {
            button.Padding = new(10, 4, 10, 4);
            button.Margin = new(0, 0, 5, 0);
            actions.Children.Add(button);
        }
        void UpdateSave() => save.IsEnabled = !string.IsNullOrWhiteSpace(input?.Text ?? node.Text);
        UpdateSave();
        if (input != null) input.TextChanged += (_, _) => UpdateSave();
        return actions;
    }

    private void LoadPromptList(string id)
    {
        if (busy || document?.PromptLists.Any(p => p.Id == id) != true) return;
        var picker = new PromptCollectionsWindow([], new PromptCollectionStore(PromptCollectionStore.DefaultDirectory), loadIntoList: true) { Owner = Shell };
        picker.Insert += presets =>
        {
            if (busy || presets.Count != 1) return;
            var preset = presets[0];
            graph.ReplacePrompt(id, preset);
            L.Set(status, "Text", L.Format("EQX2Ea", preset.Name, preset.Count));
        };
        picker.ShowDialog();
    }

    private void SavePromptList(string id)
    {
        if (busy || document?.PromptLists.FirstOrDefault(p => p.Id == id) is not { } node) return;
        var picker = new SaveFileDialog
        {
            Title = L.Get("DY3Gq0"), Filter = PromptListFiles.Filter, DefaultExt = ".cuttr-prompts", AddExtension = true,
            FileName = string.Concat(node.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c))
        };
        if (picker.ShowDialog(Shell) != true) return;
        PromptFileAction(() =>
        {
            PromptListFiles.Write(picker.FileName, new() { Name = node.Name, Text = node.Text });
            L.Set(status, "Text", L.Format("AlK8MS", picker.FileName));
        });
    }

    private void PromptFileAction(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or NotSupportedException or ArgumentException)
        {
            L.Set(status, "Text", L.Concat(L.Get("DEwfvf"),error.Message));
            MessageBox.Show(Shell, error.Message, L.Get("CC4nXc"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
