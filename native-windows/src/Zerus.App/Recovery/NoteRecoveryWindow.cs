using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zerus.App.Bulk;
using Zerus.Core.Recovery;

namespace Zerus.App.Recovery;

/// <summary>
/// Note recovery drafts (<c>MacNoteRecoveryView</c>): the text kept on this
/// PC for notes of the open vault, including notes whose original changed or
/// disappeared. Preview the retained text or the original baseline, export
/// the retained Markdown outside the vault, or discard a draft after a confirmation.
/// </summary>
internal sealed partial class NoteRecoveryWindow : Window
{
    private readonly string _root;
    private readonly ListView _list = new() { SelectionMode = ListViewSelectionMode.Single, Width = 280 };
    private readonly StackPanel _detail = new() { Spacing = 12, Padding = new Thickness(18, 0, 0, 0) };
    private readonly TextBlock _issue = BulkUi.Error(string.Empty);
    private readonly TextBlock _notice = BulkUi.Caption(string.Empty);
    private NoteDraftSnapshot _snapshot = new();
    private bool _original;

    public NoteRecoveryWindow(string root)
    {
        _root = root;
        Title = "Note recovery drafts";
        SystemBackdrop = new MicaBackdrop();
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(940 * scale), (int)(620 * scale)));
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Zerus.ico"));

        var refresh = new Button { Content = "Refresh" };
        refresh.Click += async (_, _) => await LoadAsync();
        var done = new Button { Content = "Done", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        done.Click += (_, _) => Close();
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock { Text = "Note recovery drafts", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        Grid.SetColumn(refresh, 1);
        header.Children.Add(refresh);
        Grid.SetColumn(done, 2);
        header.Children.Add(done);

        _list.SelectionChanged += (_, _) => ShowSelected();
        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        split.Children.Add(_list);
        Grid.SetColumn(_detail, 1);
        split.Children.Add(_detail);

        var layout = new Grid { RowSpacing = 10, Padding = new Thickness(24, 16, 24, 16) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.Children.Add(header);
        var caption = BulkUi.Caption("Text kept on this PC, including notes whose original file changed or disappeared.");
        Grid.SetRow(caption, 1);
        layout.Children.Add(caption);
        Grid.SetRow(split, 2);
        layout.Children.Add(split);
        var footer = new StackPanel { Spacing = 4 };
        footer.Children.Add(_issue);
        footer.Children.Add(_notice);
        Grid.SetRow(footer, 3);
        layout.Children.Add(footer);
        layout.RequestedTheme = BulkUi.Theme;
        Content = layout;
        InterfaceScale.Track(this);
        _ = LoadAsync();
    }

    private NoteDraftRecord? Selected => (_list.SelectedItem as ListViewItem)?.Tag is string id ? _snapshot.Records.FirstOrDefault(record => record.Id == id) : null;

    private async Task LoadAsync(string? select = null)
    {
        var previous = select ?? Selected?.Id;
        _issue.Text = string.Empty;
        if (NoteDraftQueue.Store is not { } store)
        {
            _issue.Text = "Recovery drafts aren’t available in this session.";
            return;
        }
        try
        {
            await NoteDraftQueue.FlushAsync();
            var root = _root;
            _snapshot = await Task.Run(() => store.Snapshot(root));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _snapshot = new NoteDraftSnapshot();
            _issue.Text = error.Message;
        }
        _issue.Text = string.Join("\n", new[] { _issue.Text }.Concat(_snapshot.Warnings).Where(text => text.Length > 0));
        _list.Items.Clear();
        foreach (var record in _snapshot.Records)
        {
            var text = new StackPanel { Spacing = 2, Padding = new Thickness(0, 4, 0, 4) };
            text.Children.Add(BulkUi.Heading(record.Title));
            text.Children.Add(BulkUi.Caption(record.Path));
            var excerpt = string.Join(' ', record.Body.Split('\n').Skip(1).Where(line => line.Trim().Length > 0)).Trim();
            if (excerpt.Length > 0) text.Children.Add(new TextBlock { Text = excerpt, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] });
            text.Children.Add(BulkUi.Caption(Models.DateDisplay.DayTime(record.Modified.ToLocalTime())));
            var item = new ListViewItem { Content = text, Tag = record.Id };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, record.Title + " " + record.Path);
            _list.Items.Add(item);
        }
        var index = _snapshot.Records.FindIndex(record => record.Id == previous);
        _list.SelectedIndex = index >= 0 ? index : _snapshot.Records.Count > 0 ? 0 : -1;
        ShowSelected();
    }

    private void ShowSelected()
    {
        _detail.Children.Clear();
        if (Selected is not { } record)
        {
            _detail.Children.Add(BulkUi.Heading("No note draft selected"));
            _detail.Children.Add(BulkUi.Caption(_snapshot.Records.Count == 0 ? "There are no readable note recovery drafts for this vault." : "Choose a draft to preview or export its retained text."));
            return;
        }
        _detail.Children.Add(BulkUi.Heading(record.Title));
        _detail.Children.Add(BulkUi.Caption(Matches(record) ? "The original still matches this draft’s saved baseline." : "The original changed or is unavailable. This preview keeps the retained text."));
        var picker = new SelectorBar();
        var retained = new SelectorBarItem { Text = "Retained text", IsSelected = !_original };
        var original = new SelectorBarItem { Text = "Original baseline", IsSelected = _original };
        picker.Items.Add(retained);
        picker.Items.Add(original);
        var preview = new TextBox
        {
            Text = _original ? record.Baseline : record.Content,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            Height = 330,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(preview, "Draft preview");
        ScrollViewer.SetVerticalScrollBarVisibility(preview, ScrollBarVisibility.Auto);
        picker.SelectionChanged += (_, _) =>
        {
            _original = picker.SelectedItem == original;
            preview.Text = _original ? record.Baseline : record.Content;
        };
        _detail.Children.Add(picker);
        _detail.Children.Add(preview);
        var actions = new Grid { ColumnSpacing = 8 };
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        actions.Children.Add(BulkUi.Caption("Exports contain Markdown text. Linked files stay in their original locations."));
        var discard = new Button { Content = "Discard…" };
        discard.Click += async (_, _) => await DiscardAsync(record);
        Grid.SetColumn(discard, 1);
        actions.Children.Add(discard);
        var export = new Button { Content = "Export text…" };
        export.Click += async (_, _) => await ExportAsync(record);
        Grid.SetColumn(export, 2);
        actions.Children.Add(export);
        _detail.Children.Add(actions);
    }

    private bool Matches(NoteDraftRecord record)
    {
        try
        {
            var file = Path.Combine(_root, record.Path.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(file) && string.Equals(Zerus.Core.VaultFiles.ReadText(file), record.Baseline, StringComparison.Ordinal);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
        {
            return false;
        }
    }

    private async Task ExportAsync(NoteDraftRecord record)
    {
        if (NoteDraftQueue.Store is not { } store) return;
        var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(AppWindow.Id) { SuggestedFileName = (record.Title.Length == 0 ? "Note" : record.Title) + " recovered" };
        picker.FileTypeChoices.Add("Markdown", [".md"]);
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        await ExportToAsync(store, record, file.Path);
    }

    internal async Task ExportToAsync(NoteDrafts store, NoteDraftRecord record, string path)
    {
        try
        {
            var root = _root;
            await Task.Run(() => store.Export(record, root, path));
            _issue.Text = string.Empty;
            _notice.Text = "Exported the retained Markdown. The private recovery draft is kept.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _notice.Text = string.Empty;
            _issue.Text = error.Message;
        }
    }

    private async Task DiscardAsync(NoteDraftRecord record)
    {
        if (NoteDraftQueue.Store is not { } store || Content is not FrameworkElement element) return;
        var dialog = new ContentDialog
        {
            XamlRoot = element.XamlRoot,
            Title = "Discard this recovery draft?",
            Content = BulkUi.Body($"The retained text for {record.Path} is deleted from this PC. The note itself is unchanged. Export it first if you may need it."),
            PrimaryButtonText = "Discard draft",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = BulkUi.Theme,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var removed = await Task.Run(() => store.Discard(record));
        _notice.Text = removed ? "The recovery draft was discarded." : string.Empty;
        _issue.Text = removed ? string.Empty : "This recovery draft changed. Refresh before discarding; it was kept.";
        await LoadAsync();
    }

    /// <summary>Test hook: exports the first draft to <paramref name="path"/>.</summary>
    internal async Task ExportFirstAsync(string path)
    {
        await LoadAsync();
        if (NoteDraftQueue.Store is { } store && _snapshot.Records.FirstOrDefault() is { } record) await ExportToAsync(store, record, path);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
