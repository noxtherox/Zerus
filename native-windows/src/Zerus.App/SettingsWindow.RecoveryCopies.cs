using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Zerus.Core;

namespace Zerus.App;

/// <summary>
/// Settings › Recovery copies (native-ios RecoveryCopiesView and
/// RecoveryCopyDetail): every recovery copy of the open vault, newest first;
/// a copy shows its unsaved drafts and each file's saved versions with the
/// choice that was applied. A copy or any single version can be exported.
/// </summary>
internal sealed partial class SettingsWindow
{
    private void BuildRecoveryCopies(StackPanel panel)
    {
        Header(panel, "Recovery copies");
        panel.Children.Add(Caption("Recovery copies keep every version reviewed during an interrupted change, including outside edits and files you chose to remove."));
        if (Vault?.Invoke() is not { } vault)
        {
            panel.Children.Add(Caption("Open a vault to see its recovery copies."));
            return;
        }
        List<VaultRecoveryCopy> copies;
        try
        {
            copies = VaultRecovery.Copies(vault.Root);
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            panel.Children.Add(Caption(error.Message));
            return;
        }
        if (copies.Count == 0)
        {
            panel.Children.Add(new TextBlock { Text = "No recovery copies", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], Margin = new Thickness(0, 12, 0, 0) });
            panel.Children.Add(Caption("A copy appears here after you resolve an interrupted change."));
            return;
        }
        var list = new StackPanel { Spacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var copy in copies)
        {
            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(new TextBlock { Text = Models.DateDisplay.DayTime(new DateTimeOffset(copy.Modified, TimeSpan.Zero).ToLocalTime()) });
            text.Children.Add(new TextBlock { Text = "Saved versions · " + VaultRecovery.Size(copy.Bytes), Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], Opacity = 0.7 });
            var open = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, MinWidth = 420 };
            AutomationProperties.SetName(open, "Recovery copy " + Path.GetFileNameWithoutExtension(copy.Path));
            var selected = copy;
            open.Click += (_, _) => ShowRecoveryCopy(vault.Root, selected);
            list.Children.Add(open);
        }
        panel.Children.Add(list);
    }

    private void ShowRecoveryCopy(string root, VaultRecoveryCopy copy)
    {
        var panel = new StackPanel { Spacing = 6, MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
        var back = new Button { Content = "‹ Recovery copies" };
        back.Click += (_, _) => Show("Recovery copies");
        panel.Children.Add(back);
        Header(panel, "Recovery copy");
        var status = Caption(string.Empty);
        AutomationProperties.SetAutomationId(status, "RecoveryCopyStatus");
        VaultRecoveryArchive archive;
        try
        {
            archive = VaultRecovery.ReadCopy(root, copy.Path);
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            panel.Children.Add(Caption(error.Message));
            _scroller.Content = panel;
            return;
        }
        panel.Children.Add(new TextBlock { Text = Models.DateDisplay.DayTime(archive.Created.ToLocalTime()) });
        panel.Children.Add(Caption("These are the exact versions seen during the review. Preview or export a version to keep a separate file."));
        var exportCopy = new Button { Content = "Export recovery copy…" };
        exportCopy.Click += async (_, _) => await ExportRecoveryAsync(status, Path.GetFileName(copy.Path), () => File.ReadAllBytes(Path.Combine(root, copy.Path.Replace('/', Path.DirectorySeparatorChar))));
        panel.Children.Add(exportCopy);
        panel.Children.Add(status);
        if (archive.Drafts.Count > 0)
        {
            Header(panel, "Unsaved drafts");
            foreach (var draft in archive.Drafts)
            {
                panel.Children.Add(VaultRecoveryDialog.Version(draft.Path, draft.Data, "Unsaved draft"));
                panel.Children.Add(ExportVersionButton(status, "Export unsaved draft of " + draft.Path, draft.Path, draft.Data));
            }
        }
        foreach (var file in archive.Files)
        {
            Header(panel, file.Path);
            foreach (var (name, data, explanation) in new[] { ("Current", file.Current, "On disk when reviewed"), ("Original", file.Original, "Before the interrupted change"), ("Intended", file.Intended, "The interrupted change’s result") })
            {
                panel.Children.Add(VaultRecoveryDialog.Version(name, data, explanation));
                if (data is not null) panel.Children.Add(ExportVersionButton(status, $"Export {name.ToLowerInvariant()} version of {file.Path}", file.Path, data));
            }
            panel.Children.Add(Caption("Chosen: " + (archive.Choices.TryGetValue(file.Path, out var choice) ? VaultRecovery.Label(choice) : "Unknown")));
        }
        _scroller.Content = panel;
    }

    private Button ExportVersionButton(TextBlock status, string name, string path, byte[] data)
    {
        var button = new Button { Content = "Export…", Margin = new Thickness(0, 0, 0, 4) };
        AutomationProperties.SetName(button, name);
        button.Click += async (_, _) => await ExportRecoveryAsync(status, Path.GetFileName(path), () => data);
        return button;
    }

    /// <summary>Saves bytes to a file the user picks (RecoveryVersionPreview share).</summary>
    private async Task ExportRecoveryAsync(TextBlock status, string suggested, Func<byte[]> bytes)
    {
        var name = suggested is "" or "." or ".." ? "Recovered file" : suggested;
        var extension = Path.GetExtension(name) is { Length: > 1 } found ? found : ".txt";
        var target = await Links.LinkUi.PickSaveFileAsync(AppWindow.Id, Path.GetFileNameWithoutExtension(name), extension.TrimStart('.').ToUpperInvariant() + " file", extension);
        if (target is null) return;
        try
        {
            var data = bytes();
            await File.WriteAllBytesAsync(target, data);
            status.Text = "Exported to " + target;
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            status.Text = error.Message;
        }
    }
}
