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
/// rendered with their saved image snapshots, as Markdown source, or compared
/// with their parent; Keep and label a version (or un-keep it); restore after
/// a side-by-side review. Shared with Mac and iPhone.
/// </summary>
internal sealed partial class HistoryWindow : Window
{
    private readonly string _root;
    private readonly string _notePath;
    private readonly Func<string> _currentRevision;
    private readonly Func<Task> _restored;
    private readonly ListView _list = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly ScrollViewer _previewScroller = new() { Padding = new Thickness(12), CornerRadius = new CornerRadius(6) };
    private readonly TextBlock _heading = new() { Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _detail = new() { Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _notice = new() { Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], TextWrapping = TextWrapping.Wrap, Opacity = 0.75 };
    private readonly CheckBox _source = new() { Content = "Show Markdown & properties" };
    private readonly CheckBox _compareParent = new() { Content = "Compare with parent" };
    private readonly CheckBox _keptBox = new() { Content = "Keep version", MinWidth = 0 };
    private readonly TextBox _label = new() { PlaceholderText = "Version label (optional)", MinWidth = 260 };
    private readonly Button _saveLabel = new() { Content = "Save label & keep" };
    private readonly Button _historySettings = new() { Content = "History settings…" };
    private readonly Button _reviewRestore = new() { Content = "Review restore…", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
    private readonly StackPanel _historyActions = new() { Spacing = 8 };
    private readonly Grid _browser = new();
    private readonly Grid _review = new() { Padding = new Thickness(16, 12, 16, 12), RowSpacing = 8, Visibility = Visibility.Collapsed };
    private HistoryListing? _listing;
    private bool _annotating;

    public HistoryWindow(string root, string notePath, string title, Func<string> currentRevision, Func<Task> restored)
    {
        _root = root;
        _notePath = notePath;
        _currentRevision = currentRevision;
        _restored = restored;
        Title = $"Version History – {title}";
        SystemBackdrop = new MicaBackdrop();
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(1080 * scale), (int)(760 * scale)));
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Zerus.ico"));

        _source.Checked += (_, _) => ShowSelected();
        _source.Unchecked += (_, _) => ShowSelected();
        _compareParent.Checked += (_, _) => ShowSelected();
        _compareParent.Unchecked += (_, _) => ShowSelected();
        _list.SelectionChanged += (_, _) =>
        {
            _notice.Text = string.Empty;
            ShowSelected();
        };
        _keptBox.Checked += (_, _) => UpdateAnnotation();
        _keptBox.Unchecked += (_, _) => UpdateAnnotation();
        _label.TextChanged += (_, _) => UpdateAnnotation();
        _saveLabel.Click += async (_, _) => await SaveAnnotationAsync();
        _historySettings.Click += (_, _) => SettingsWindow.ShowSinglePage("Version history");
        _reviewRestore.Click += async (_, _) => await ReviewRestoreAsync();

        var left = new Grid { Padding = new Thickness(12), RowSpacing = 8 };
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        left.Children.Add(new TextBlock { Text = notePath, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetRow(_list, 1);
        left.Children.Add(_list);

        // Automatic versions (MacRecoveryView): Keep and label, then the history footer.
        var annotation = new Grid { ColumnSpacing = 8 };
        annotation.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        annotation.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        annotation.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_label, "Version label (optional)");
        annotation.Children.Add(_keptBox);
        Grid.SetColumn(_label, 1);
        annotation.Children.Add(_label);
        Grid.SetColumn(_saveLabel, 2);
        annotation.Children.Add(_saveLabel);
        var restoreRow = new Grid { ColumnSpacing = 8 };
        restoreRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        restoreRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        restoreRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        restoreRow.Children.Add(_historySettings);
        var hint = new TextBlock { Text = "Restoring requires a review first.", Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(hint, 1);
        restoreRow.Children.Add(hint);
        Grid.SetColumn(_reviewRestore, 2);
        restoreRow.Children.Add(_reviewRestore);
        _historyActions.Children.Add(annotation);
        _historyActions.Children.Add(restoreRow);

        var revisionActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var button in RevisionButtons()) revisionActions.Children.Add(button);
        var footer = new StackPanel { Spacing = 8 };
        footer.Children.Add(_historyActions);
        footer.Children.Add(revisionActions);
        footer.Children.Add(_notice);

        var toggles = new Grid();
        toggles.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toggles.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toggles.Children.Add(_source);
        Grid.SetColumn(_compareParent, 1);
        toggles.Children.Add(_compareParent);

        var right = new Grid { Padding = new Thickness(16, 12, 16, 12), RowSpacing = 8 };
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
        {
            right.RowDefinitions.Add(new RowDefinition { Height = height });
        }
        right.Children.Add(_heading);
        Grid.SetRow(_detail, 1);
        right.Children.Add(_detail);
        Grid.SetRow(toggles, 2);
        right.Children.Add(toggles);
        _previewScroller.Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"];
        Grid.SetRow(_previewScroller, 3);
        right.Children.Add(_previewScroller);
        Grid.SetRow(footer, 4);
        right.Children.Add(footer);

        _browser.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        _browser.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(right, 1);
        _browser.Children.Add(left);
        _browser.Children.Add(right);

        var layout = new Grid();
        layout.Children.Add(_browser);
        layout.Children.Add(_review);
        layout.RequestedTheme = AppSettings.Current.Appearance switch { "light" => ElementTheme.Light, "dark" => ElementTheme.Dark, _ => ElementTheme.Default };
        Content = layout;
        InterfaceScale.Track(this);
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        var previous = Selected?.Id;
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
            var item = new ListViewItem { Content = row, Tag = entry };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, DisplayTitle(entry) + ", " + entry.Detail);
            _list.Items.Add(item);
        }
        var problems = _listing.Problems.Concat(new[] { _listing.HistoryIssue, _listing.RevisionIssue }.OfType<string>()).ToList();
        if (_list.Items.Count == 0)
        {
            _heading.Text = "No saved versions yet";
            _detail.Text = problems.Count > 0 ? string.Join("\n", problems)
                : _listing.Settings.Enabled ? "Versions are recorded as you edit, on this PC and your other devices." : "Version history is turned off for this vault.";
            _previewScroller.Content = null;
            _historyActions.Visibility = Visibility.Collapsed;
            _compareParent.Visibility = Visibility.Collapsed;
            UpdateRevisionButtons();
            return;
        }
        if (problems.Count > 0) _detail.Text = string.Join("\n", problems);
        // Keep a valid selection; otherwise show the newest version (MacRecoveryView reload).
        var index = _list.Items.Cast<ListViewItem>().ToList().FindIndex(item => (item.Tag as HistoryEntry)?.Id == previous);
        _list.SelectedIndex = Math.Max(0, index);
    }

    /// <summary>The label, else the local date and time (the Mac shows the raw timestamp).</summary>
    private static string DisplayTitle(HistoryEntry entry) =>
        entry.Kind == HistoryEntryKind.Revision ? entry.Title
        : entry.Label ?? (entry.Date is { } date ? Models.DateDisplay.DayTime(date) : null) ?? entry.Title;

    private HistoryEntry? Selected => (_list.SelectedItem as ListViewItem)?.Tag as HistoryEntry;

    private void ShowSelected()
    {
        if (Selected is not { } entry || _listing is null) return;
        var automatic = entry.Kind == HistoryEntryKind.Automatic;
        _heading.Text = DisplayTitle(entry);
        _detail.Text = entry.Detail + (entry.Label is { Length: > 0 } label ? $" · “{label}”" : string.Empty);
        _historyActions.Visibility = automatic ? Visibility.Visible : Visibility.Collapsed;
        _compareParent.Visibility = automatic ? Visibility.Visible : Visibility.Collapsed;
        var comparing = automatic && _compareParent.IsChecked == true;
        _source.Content = comparing ? "Show internal properties" : "Show Markdown & properties";
        _reviewRestore.IsEnabled = automatic && !entry.Incomplete;
        _annotating = true;
        _keptBox.IsChecked = entry.Kept;
        _label.Text = entry.Label ?? string.Empty;
        _annotating = false;
        _keptBox.IsEnabled = _label.IsEnabled = automatic && !entry.Incomplete;
        UpdateAnnotation();
        UpdateRevisionButtons();
        var source = _source.IsChecked == true;
        _previewScroller.Content = comparing ? ParentComparison(entry, source) : Body(entry, source);
    }

    /// <summary>The selected version as a page: an automatic version shows
    /// its frozen image snapshots; a revision its frozen file copies.</summary>
    private FrameworkElement Body(HistoryEntry entry, bool source)
    {
        try
        {
            if (entry.Kind == HistoryEntryKind.Automatic)
            {
                return source
                    ? HistoryPreview.Build(NoteHistory.Read(entry), source: true, _ => null)
                    : SavedImagesPreview(entry);
            }
            return WithSavedFiles(NoteHistory.Read(entry), HistoryPreview.Build(NoteHistory.Read(entry), source, reference => HistoryPreview.VaultImage(_root, _notePath, reference)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or InvalidOperationException or HistoryException)
        {
            return Unavailable("Saved text unavailable", "This version has missing text. Restore its required history records before comparing.");
        }
    }

    /// <summary>“Compare with parent” (MacRecoveryView parentComparison).</summary>
    private StackPanel ParentComparison(HistoryEntry entry, bool source)
    {
        string content;
        try
        {
            content = NoteHistory.Read(entry);
        }
        catch (HistoryException)
        {
            return Unavailable("Saved text unavailable", "This version has missing text. Restore its required history records before comparing.");
        }
        string before;
        string caption;
        if (entry.ParentId is null)
        {
            before = string.Empty;
            caption = "Initial version · compared with an empty note";
        }
        else
        {
            // A parent with its text compares even when its images are incomplete.
            HistoryEntry parent;
            try
            {
                parent = NoteHistory.Parent(_listing!, entry) ?? throw new HistoryException("Parent version unavailable.");
                before = NoteHistory.Read(parent);
            }
            catch (HistoryException)
            {
                return Unavailable("Parent version unavailable", "Restore the missing or incomplete parent record to compare these versions. Its saved data is preserved.");
            }
            caption = "Compared with " + (parent.Label ?? DisplayTitle(parent));
        }
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = caption, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], Opacity = 0.7 });
        panel.Children.Add(Difference(source ? before : NoteHistory.Stripped(before), source ? content : NoteHistory.Stripped(content)));
        return panel;
    }

    private static RichTextBlock Difference(string before, string after)
    {
        var text = new RichTextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 13 };
        var paragraph = new Paragraph();
        var report = NoteHistory.Diff(before, after);
        if (report.Added == 0 && report.Removed == 0)
        {
            paragraph.Inlines.Add(new Run { Text = "No text changes." });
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
        text.Blocks.Add(paragraph);
        return text;
    }

    private static StackPanel Unavailable(string title, string description)
    {
        var panel = new StackPanel { Spacing = 6, Padding = new Thickness(8) };
        panel.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
        panel.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, Opacity = 0.75 });
        return panel;
    }

    // ---- Keep and label (“Save label & keep”) ----

    private void UpdateAnnotation()
    {
        if (_annotating) return;
        _saveLabel.IsEnabled = Selected is { Kind: HistoryEntryKind.Automatic, Incomplete: false } entry
            && (_keptBox.IsChecked == true != entry.Kept || _label.Text.Trim() != (entry.Label ?? string.Empty));
    }

    private async Task SaveAnnotationAsync()
    {
        if (Selected is not { Kind: HistoryEntryKind.Automatic } entry) return;
        var kept = _keptBox.IsChecked == true;
        var label = _label.Text;
        try
        {
            await Task.Run(() => NoteHistory.Annotate(_root, _notePath, entry, kept, label));
            await LoadAsync();
            _notice.Text = "Version label and Keep saved.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
        {
            _detail.Text = error.Message;
        }
    }

    // ---- Review restore (MacRecoveryView reviewPane) ----

    private async Task ReviewRestoreAsync()
    {
        if (Selected is not { Kind: HistoryEntryKind.Automatic } entry) return;
        HistoryRestorePlan plan;
        try
        {
            var expected = _currentRevision();
            plan = await Task.Run(() => NoteHistory.PrepareRestore(_root, _notePath, entry, expected));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or EditException)
        {
            _detail.Text = error is EditException
                ? "The note changed on disk or has unsaved edits. Let it save or reload, then review the restore again."
                : error.Message;
            return;
        }
        ShowReview(plan, source: false);
    }

    private void ShowReview(HistoryRestorePlan plan, bool source)
    {
        _review.Children.Clear();
        _review.RowDefinitions.Clear();
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto })
        {
            _review.RowDefinitions.Add(new RowDefinition { Height = height });
        }
        var title = NoteOperations.AppleTitle(_notePath, plan.Current);
        _review.Children.Add(new TextBlock { Text = "Restore version · " + title, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], TextWrapping = TextWrapping.Wrap });
        var explanation = new TextBlock
        {
            Text = "Restore this saved text and its image snapshots. Current Zerus identity and file metadata stay in place; other historical properties can change. The current text remains in automatic history when history is enabled.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75,
        };
        Grid.SetRow(explanation, 1);
        _review.Children.Add(explanation);
        var toggle = new CheckBox { Content = "Show Markdown & properties", IsChecked = source };
        toggle.Checked += (_, _) => ShowReview(plan, source: true);
        toggle.Unchecked += (_, _) => ShowReview(plan, source: false);
        Grid.SetRow(toggle, 2);
        _review.Children.Add(toggle);

        var staged = plan.Files.ToDictionary(file => file.Path, file => file.Bytes, StringComparer.Ordinal);
        var columns = new Grid { ColumnSpacing = 12 };
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        columns.Children.Add(Comparison("Current note", HistoryPreview.Build(plan.Current, source, reference => HistoryPreview.VaultImage(_root, _notePath, reference))));
        // The result's images are the snapshots staged for assets/restored-…, shown before they exist.
        var result = Comparison("Result after confirmation", HistoryPreview.Build(plan.Content, source, reference => staged.GetValueOrDefault(reference)));
        Grid.SetColumn(result, 1);
        columns.Children.Add(result);
        Grid.SetRow(columns, 3);
        _review.Children.Add(columns);

        if (plan.Files.Count > 0)
        {
            var files = new StackPanel { Spacing = 2 };
            files.Children.Add(new TextBlock { Text = $"New saved file snapshots: {plan.Files.Count}", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 12 });
            files.Children.Add(new TextBlock { Text = string.Join("   ", plan.Files.Select(file => "Result: " + Path.GetFileName(file.Path))), FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap });
            Grid.SetRow(files, 4);
            _review.Children.Add(files);
        }
        var issue = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"], IsTextSelectionEnabled = true };
        Grid.SetRow(issue, 5);
        _review.Children.Add(issue);

        var buttons = new Grid { ColumnSpacing = 8 };
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var back = new Button { Content = "Back" };
        var cancel = new Button { Content = "Cancel" };
        var confirm = new Button { Content = "Restore version", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        back.Click += (_, _) => CloseReview();
        cancel.Click += (_, _) => CloseReview();
        confirm.Click += async (_, _) =>
        {
            confirm.IsEnabled = back.IsEnabled = cancel.IsEnabled = false;
            try
            {
                await Task.Run(() => NoteHistory.ApplyRestore(_root, plan));
                CloseReview();
                await _restored();
                await LoadAsync();
                _notice.Text = "Restore version saved.";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or EditException)
            {
                issue.Text = error is EditException
                    ? "The note changed since this review. Go back and review the restore again."
                    : error.Message;
                back.IsEnabled = cancel.IsEnabled = true;
            }
        };
        buttons.Children.Add(back);
        Grid.SetColumn(cancel, 2);
        buttons.Children.Add(cancel);
        Grid.SetColumn(confirm, 3);
        buttons.Children.Add(confirm);
        Grid.SetRow(buttons, 6);
        _review.Children.Add(buttons);
        _browser.Visibility = Visibility.Collapsed;
        _review.Visibility = Visibility.Visible;
    }

    private static Grid Comparison(string title, FrameworkElement body)
    {
        var column = new Grid { RowSpacing = 4 };
        column.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        column.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        column.Children.Add(new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 12 });
        var scroller = new ScrollViewer
        {
            Content = body,
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(6),
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(scroller, title);
        Grid.SetRow(scroller, 1);
        column.Children.Add(scroller);
        return column;
    }

    private void CloseReview()
    {
        _review.Visibility = Visibility.Collapsed;
        _review.Children.Clear();
        _browser.Visibility = Visibility.Visible;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
