using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.Core.History;

namespace Zerus.App;

/// <summary>
/// Saved images and files of a version (MacRecoveryView): an automatic
/// version loads its frozen images eight at a time with Previous images /
/// Next images and Reload saved images; a revision lists its saved files,
/// each opening a read-only copy in its default app.
/// </summary>
internal sealed partial class HistoryWindow
{
    private int _imagePage;
    private string? _imagePageFor;

    private StackPanel SavedImagesPreview(HistoryEntry entry)
    {
        if (_imagePageFor != entry.Id)
        {
            _imagePageFor = entry.Id;
            _imagePage = 0;
        }
        var images = HistorySavedFiles.Images(entry);
        var pages = HistorySavedFiles.Pages(images.Count);
        _imagePage = Math.Clamp(_imagePage, 0, pages - 1);
        var shown = HistorySavedFiles.Page(images, _imagePage).ToHashSet(StringComparer.Ordinal);
        var all = images.ToHashSet(StringComparer.Ordinal);
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(HistoryPreview.Build(
            NoteHistory.Preview(entry),
            source: false,
            reference => shown.Contains(reference) ? NoteHistory.FrozenImage(_root, reference) : null,
            reference => all.Contains(reference) && !shown.Contains(reference)));
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (images.Count > 0)
        {
            var first = _imagePage * HistorySavedFiles.PageSize + 1;
            var last = Math.Min(images.Count, (_imagePage + 1) * HistorySavedFiles.PageSize);
            bar.Children.Add(new TextBlock
            {
                Text = $"Saved images {first}–{last} of {images.Count}",
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Opacity = 0.7,
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (pages > 1)
            {
                bar.Children.Add(PageButton("Previous images", _imagePage > 0, -1));
                bar.Children.Add(PageButton("Next images", _imagePage + 1 < pages, 1));
            }
        }
        var reload = new Button { Content = "Reload saved images" };
        reload.Click += (_, _) => ShowSelected();
        bar.Children.Add(reload);
        panel.Children.Add(bar);
        return panel;
    }

    private Button PageButton(string text, bool enabled, int step)
    {
        var button = new Button { Content = text, IsEnabled = enabled };
        button.Click += (_, _) =>
        {
            _imagePage += step;
            ShowSelected();
        };
        return button;
    }

    /// <summary>A revision's preview with a row of its saved files.</summary>
    private FrameworkElement WithSavedFiles(string content, FrameworkElement preview)
    {
        var files = HistorySavedFiles.Files(content);
        if (files.Count == 0) return preview;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(new TextBlock { Text = "Saved files", Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center });
        foreach (var file in files)
        {
            var button = new Button { Content = file.Name };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Open saved file " + file.Name);
            ToolTipService.SetToolTip(button, file.Path ?? "External connection");
            button.Click += async (_, _) => await OpenSavedFileAsync(file);
            row.Children.Add(button);
        }
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new ScrollViewer { Content = row, HorizontalScrollMode = ScrollMode.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollMode = ScrollMode.Disabled });
        panel.Children.Add(preview);
        return panel;
    }

    /// <summary>Opens a read-only temporary copy, so the saved revision file
    /// itself can never be changed by another app.</summary>
    private async Task OpenSavedFileAsync(HistorySavedFile file)
    {
        try
        {
            var root = _root;
            var copy = await Task.Run(() =>
            {
                var bytes = HistorySavedFiles.Read(root, file);
                var folder = Path.Combine(Path.GetTempPath(), "Zerus", "Saved revision files", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                var name = string.Concat(file.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c)).Trim();
                var target = Path.Combine(folder, name.Length == 0 ? "Saved file" : name);
                File.WriteAllBytes(target, bytes);
                File.SetAttributes(target, FileAttributes.ReadOnly);
                return target;
            });
            if (App.Automation)
            {
                _notice.Text = "Saved file copy: " + copy;
                return;
            }
            if (!await Links.LinkUi.OpenWithDefaultAppAsync(copy)) _notice.Text = "Windows couldn't open this saved file.";
        }
        catch (Exception error) when (error is HistoryException or IOException or UnauthorizedAccessException)
        {
            _notice.Text = error.Message;
        }
    }
}
