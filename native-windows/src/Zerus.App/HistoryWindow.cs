using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Zerus.App.Models;
using Zerus.Core;
using Zerus.Core.History;

namespace Zerus.App;

/// <summary>
/// Version History for one note (macOS MacRecoveryView): automatic versions
/// and revisions from <c>.zerus/history</c> and <c>.zerus/revisions</c>,
/// shown as text or as changes from the previous version, with Restore and
/// Keep this version. Shared with Mac and iPhone.
/// </summary>
internal sealed partial class HistoryWindow : Window
{
    private readonly string _root;
    private readonly string _notePath;
    private readonly Func<string> _currentRevision;
    private readonly Func<Task> _restored;
    private readonly ListView _list = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly RichTextBlock _preview = new() { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 13 };
    private readonly TextBlock _heading = new() { Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _detail = new() { Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], TextWrapping = TextWrapping.Wrap };
    private readonly RadioButtons _mode = new() { MaxColumns = 2 };
    private readonly Button _restore = new() { Content = "Restore this version", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
    private readonly Button _keep = new() { Content = "Keep this version…" };
    private HistoryListing? _listing;

    public HistoryWindow(string root, string notePath, string title, Func<string> currentRevision, Func<Task> restored)
    {
        _root = root;
        _notePath = notePath;
        _currentRevision = currentRevision;
        _restored = restored;
        Title = $"Version History – {title}";
        SystemBackdrop = new MicaBackdrop();
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(1040 * scale), (int)(720 * scale)));
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Zerus.ico"));

        _mode.Items.Add(new RadioButton { Content = "Changes", Tag = "changes" });
        _mode.Items.Add(new RadioButton { Content = "Full text", Tag = "text" });
        _mode.SelectedIndex = 0;
        _mode.SelectionChanged += (_, _) => ShowSelected();
        _list.SelectionChanged += (_, _) => ShowSelected();
        _restore.Click += async (_, _) => await RestoreAsync();
        _keep.Click += async (_, _) => await KeepAsync();

        var left = new Grid { Padding = new Thickness(12), RowSpacing = 8 };
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        left.Children.Add(new TextBlock { Text = notePath, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetRow(_list, 1);
        left.Children.Add(_list);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(_restore);
        actions.Children.Add(_keep);
        var revisionActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var button in RevisionButtons()) revisionActions.Children.Add(button);
        var footer = new StackPanel { Spacing = 8 };
        footer.Children.Add(actions);
        footer.Children.Add(revisionActions);
        var right = new Grid { Padding = new Thickness(16, 12, 16, 12), RowSpacing = 8 };
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
        {
            right.RowDefinitions.Add(new RowDefinition { Height = height });
        }
        right.Children.Add(_heading);
        Grid.SetRow(_detail, 1);
        right.Children.Add(_detail);
        Grid.SetRow(_mode, 2);
        right.Children.Add(_mode);
        var scroller = new ScrollViewer { Content = _preview, Padding = new Thickness(12), CornerRadius = new CornerRadius(6), Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"] };
        Grid.SetRow(scroller, 3);
        right.Children.Add(scroller);
        Grid.SetRow(footer, 4);
        right.Children.Add(footer);

        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(right, 1);
        layout.Children.Add(left);
        layout.Children.Add(right);
        layout.RequestedTheme = AppSettings.Current.Appearance switch { "light" => ElementTheme.Light, "dark" => ElementTheme.Dark, _ => ElementTheme.Default };
        Content = layout;
        InterfaceScale.Track(this);
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            _listing = await Task.Run(() => NoteHistory.List(_root, _notePath));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or System.Text.Json.JsonException)
        {
            _heading.Text = "Version history is unavailable";
            _detail.Text = error.Message;
            return;
        }
        _list.Items.Clear();
        foreach (var entry in _listing.Versions.Concat(_listing.Revisions))
        {
            var row = new StackPanel { Padding = new Thickness(4, 6, 4, 6), Spacing = 2, Tag = entry };
            row.Children.Add(new TextBlock { Text = DisplayTitle(entry) + (entry.Kept ? " ★" : string.Empty), TextTrimming = TextTrimming.CharacterEllipsis });
            row.Children.Add(new TextBlock { Text = entry.Detail, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis });
            _list.Items.Add(new ListViewItem { Content = row, Tag = entry });
        }
        var problems = _listing.Problems.Concat(new[] { _listing.HistoryIssue, _listing.RevisionIssue }.OfType<string>()).ToList();
        if (_list.Items.Count == 0)
        {
            _heading.Text = "No saved versions yet";
            _detail.Text = problems.Count > 0 ? string.Join("\n", problems)
                : _listing.Settings.Enabled ? "Versions are recorded as you edit, on this PC and your other devices." : "Version history is turned off for this vault.";
            _restore.IsEnabled = _keep.IsEnabled = false;
            UpdateRevisionButtons();
            return;
        }
        if (problems.Count > 0) _detail.Text = string.Join("\n", problems);
        _list.SelectedIndex = 0;
    }

    /// <summary>The label, else the local date and time (the Mac shows the raw timestamp).</summary>
    private static string DisplayTitle(HistoryEntry entry) =>
        entry.Kind == HistoryEntryKind.Revision ? entry.Title
        : entry.Label ?? (entry.Date is { } date ? Models.DateDisplay.DayTime(date) : null) ?? entry.Title;

    private HistoryEntry? Selected => (_list.SelectedItem as ListViewItem)?.Tag as HistoryEntry;

    private void ShowSelected()
    {
        if (Selected is not { } entry || _listing is null) return;
        _heading.Text = DisplayTitle(entry);
        _detail.Text = entry.Detail + (entry.Label is { Length: > 0 } label ? $" · “{label}”" : string.Empty);
        _restore.IsEnabled = !entry.Incomplete && !entry.Current;
        _keep.IsEnabled = entry.Kind != HistoryEntryKind.Revision && !entry.Incomplete;
        UpdateRevisionButtons();
        _preview.Blocks.Clear();
        var paragraph = new Paragraph();
        try
        {
            var text = NoteHistory.Stripped(NoteHistory.Read(entry));
            if ((_mode.SelectedItem as RadioButton)?.Tag as string == "text")
            {
                paragraph.Inlines.Add(new Run { Text = text });
            }
            else
            {
                var parent = NoteHistory.Parent(_listing, entry);
                var before = parent is null ? string.Empty : NoteHistory.Stripped(NoteHistory.Read(parent));
                var report = NoteHistory.Diff(before, text);
                if (report.Added == 0 && report.Removed == 0)
                {
                    paragraph.Inlines.Add(new Run { Text = parent is null ? text : "No text changes from the previous version (only metadata changed)." });
                }
                foreach (var line in report.Lines.Where(line => line.Kind != HistoryDifferenceKind.Same || report.Lines.Count < 400))
                {
                    var run = new Run { Text = (line.Kind switch { HistoryDifferenceKind.Added => "+ ", HistoryDifferenceKind.Removed => "− ", _ => "  " }) + line.Text + "\n" };
                    if (line.Kind == HistoryDifferenceKind.Added) run.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x2F, 0x9E, 0x63));
                    if (line.Kind == HistoryDifferenceKind.Removed) run.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xD8, 0x4B, 0x40));
                    if (line.Kind == HistoryDifferenceKind.Same) run.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0x90, 0x80, 0x80, 0x80));
                    paragraph.Inlines.Add(run);
                }
                if (report.Coarse) paragraph.Inlines.Add(new Run { Text = "\n(Large change: compared line by line in blocks.)" });
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or InvalidOperationException)
        {
            paragraph.Inlines.Add(new Run { Text = "This version can't be read: " + error.Message });
        }
        _preview.Blocks.Add(paragraph);
    }

    private async Task RestoreAsync()
    {
        if (Selected is not { } entry || Content is not FrameworkElement root) return;
        var confirm = new ContentDialog
        {
            XamlRoot = root.XamlRoot,
            Title = "Restore this version?",
            Content = "The note's text becomes this version. The current text stays in Version History, and Zerus-managed properties (id, pinned, archived) are kept.",
            PrimaryButtonText = "Restore",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = root.RequestedTheme,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        try
        {
            var revision = _currentRevision();
            await Task.Run(() => NoteHistory.Restore(_root, _notePath, entry, revision));
            await _restored();
            await LoadAsync();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or EditException)
        {
            _detail.Text = error is EditException { Kind: EditErrorKind.Conflict } ? "The note changed while restoring. Close and reopen Version History, then try again." : error.Message;
        }
    }

    private async Task KeepAsync()
    {
        if (Selected is not { } entry || Content is not FrameworkElement root) return;
        var box = new TextBox { Header = "Label (optional)", Text = entry.Label ?? string.Empty, MinWidth = 320 };
        var dialog = new ContentDialog
        {
            XamlRoot = root.XamlRoot,
            Title = "Keep this version",
            Content = box,
            PrimaryButtonText = "Keep",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = root.RequestedTheme,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        try
        {
            var label = box.Text.Trim();
            await Task.Run(() => NoteHistory.KeepVersion(_root, _notePath, entry, label.Length == 0 ? null : label));
            await LoadAsync();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
        {
            _detail.Text = error.Message;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
