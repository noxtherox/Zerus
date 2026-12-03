using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zerus.Core;
using Zerus.Core.Bulk;

namespace Zerus.App.Bulk;

/// <summary>Called after files changed: re-read <c>changed</c>, drop
/// <c>removed</c>, follow <c>mapping</c> (old path → new path).</summary>
internal delegate Task VaultChanged(IReadOnlyList<string> changed, IReadOnlyList<string> removed, IReadOnlyDictionary<string, string> mapping);

/// <summary>
/// Undo or Redo of a move receipt after a review (macOS
/// MacNoteMoveHistoryView): the moves, each note's changes and shared
/// settings, then "Undo reviewed moves" / "Redo reviewed moves".
/// </summary>
internal static class MoveHistoryDialog
{
    public static async Task<bool> ShowAsync(XamlRoot xamlRoot, string root, string id, bool undo, VaultChanged changed, Func<string, Task<bool>>? save)
    {
        if (save is not null && !await save("Couldn't review " + (undo ? "Undo" : "Redo")))
        {
            return false;
        }
        var action = undo ? "Undo" : "Redo";
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = action + " note moves",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = BulkUi.Theme,
        };
        var issue = BulkUi.Error(string.Empty);
        var panel = new StackPanel { Spacing = 10, MinWidth = 560 };
        NoteMoveHistoryReview? review = null;
        try
        {
            review = await Task.Run(() => NoteMoveBatch.PrepareHistory(root, id, undo, Recovery.NoteDraftQueue.Guard(root)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or VaultException)
        {
            issue.Text = error.Message;
        }
        if (review is not null)
        {
            panel.Children.Add(BulkUi.Caption(undo
                ? "Restore original paths, folder definitions and reference text together. Attachment files stay in place. Later edits to affected notes or settings block Undo. Unrelated notes are preserved."
                : "Repeat the saved moves, folder definitions and reference changes together. Attachment files stay in place. Later edits to affected notes or settings, new incoming references or occupied paths block Redo. Unrelated notes are preserved."));
            foreach (var move in review.Record.Moves)
            {
                panel.Children.Add(BulkUi.Body((undo ? "↩ " + move.Destination + " → " + move.Source : "↪ " + move.Source + " → " + move.Destination)));
            }
            panel.Children.Add(BulkUi.Heading("Note changes"));
            foreach (var (path, before, after) in review.NoteChanges) panel.Children.Add(BulkUi.Difference(path, before, after));
            if (review.SettingChanges.Count > 0)
            {
                panel.Children.Add(BulkUi.Heading("Shared settings"));
                foreach (var (path, before, after) in review.SettingChanges) panel.Children.Add(BulkUi.Difference(path, before, after));
            }
            dialog.PrimaryButtonText = action + " reviewed moves";
        }
        panel.Children.Add(issue);
        dialog.Content = BulkUi.Scroll(panel, 540);
        var applied = false;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            if (review is null) return;
            var deferral = args.GetDeferral();
            try
            {
                var reviewed = review;
                await Task.Run(() => NoteMoveBatch.ApplyHistory(reviewed, Recovery.NoteDraftQueue.Guard(reviewed.Root)));
                applied = true;
                await changed(reviewed.ChangedPaths, reviewed.RemovedPaths, NoteMoveBatch.Mapping(reviewed));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
            {
                issue.Text = error.Message;
                args.Cancel = true;
                dialog.PrimaryButtonText = string.Empty;
            }
            finally
            {
                deferral.Complete();
            }
        };
        await dialog.ShowAsync();
        return applied;
    }
}

/// <summary>
/// Organization history (macOS MacBulkHistoryView): note moves and pin,
/// archive and property changes with a reviewed Undo or Redo. Later changes
/// to affected notes, settings or incoming references can block older
/// receipts; unrelated notes are preserved.
/// </summary>
internal sealed partial class OrganizationHistoryWindow : Window
{
    private readonly string _root;
    private readonly VaultChanged _changed;
    private readonly Func<string, Task<bool>> _save;
    private readonly StackPanel _moves = new() { Spacing = 8 };
    private readonly StackPanel _records = new() { Spacing = 8 };
    private readonly TextBlock _issue = BulkUi.Error(string.Empty);
    private bool _busy;

    public OrganizationHistoryWindow(string root, VaultChanged changed, Func<string, Task<bool>> save)
    {
        _root = root;
        _changed = changed;
        _save = save;
        Title = "Organization history";
        SystemBackdrop = new MicaBackdrop();
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(760 * scale), (int)(600 * scale)));
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Zerus.ico"));

        var refresh = new Button { Content = "Refresh" };
        refresh.Click += async (_, _) => await LoadAsync();
        var done = new Button { Content = "Done", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        done.Click += (_, _) => Close();
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock { Text = "Organization history", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        Grid.SetColumn(refresh, 1);
        header.Children.Add(refresh);
        Grid.SetColumn(done, 2);
        header.Children.Add(done);

        var content = new StackPanel { Spacing = 12, Padding = new Thickness(24, 16, 24, 24) };
        content.Children.Add(header);
        content.Children.Add(BulkUi.Caption("Review Undo and Redo for note moves, pin, archive and property changes. Later changes to affected notes, settings or incoming references can block older move receipts. Unrelated notes are preserved."));
        content.Children.Add(_issue);
        content.Children.Add(_moves);
        content.Children.Add(_records);
        var layout = new ScrollViewer { Content = content };
        layout.RequestedTheme = BulkUi.Theme;
        Content = layout;
        InterfaceScale.Track(this);
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        _issue.Text = string.Empty;
        NoteMoveHistoryListing moves;
        List<BulkRecord> records = [];
        string? recordIssue = null;
        try
        {
            moves = await Task.Run(() => NoteMoveBatch.History(_root));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
        {
            moves = new NoteMoveHistoryListing(new List<NoteMoveRecord>(), new List<string> { error.Message });
        }
        try
        {
            records = await Task.Run(() => BulkHistory.Read(File.Exists(Path.Combine(_root, ".zerus", "native-bulk-history.json")) ? File.ReadAllBytes(Path.Combine(_root, ".zerus", "native-bulk-history.json")) : null));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
        {
            recordIssue = error.Message;
        }
        _issue.Text = string.Join("\n", moves.Issues.Append(recordIssue).OfType<string>());

        _moves.Children.Clear();
        if (moves.Records.Count > 0)
        {
            _moves.Children.Add(BulkUi.Heading("Note moves"));
            foreach (var record in moves.Records)
            {
                var label = BulkUi.Plural(record.Moves.Count, "note moved", "notes moved") + (record.Undone ? " · Undone" : string.Empty);
                _moves.Children.Add(Row(label, record.When, record.Undone ? "Review move Redo" : "Review move Undo", async () =>
                {
                    if (Content is FrameworkElement element && await MoveHistoryDialog.ShowAsync(element.XamlRoot, _root, record.Id, !record.Undone, _changed, _save))
                    {
                        await LoadAsync();
                    }
                }));
            }
        }
        _records.Children.Clear();
        _records.Children.Add(BulkUi.Heading("Pin, archive and property changes"));
        if (records.Count == 0)
        {
            _records.Children.Add(BulkUi.Caption(recordIssue is null ? "No bulk changes in the last 90 days." : "This history can’t be read here; its file is unchanged."));
        }
        foreach (var record in records)
        {
            _records.Children.Add(Row(record.Label + " · " + record.Status, record.Date, record.AppliedCount == 0 ? "Review redo" : "Review undo",
                () => ReviewBulkAsync(record.Id, undo: record.AppliedCount > 0)));
        }
    }

    private Grid Row(string label, DateTimeOffset date, string action, Func<Task> review)
    {
        var row = new Grid
        {
            ColumnSpacing = 12,
            Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(6),
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(BulkUi.Body(label));
        text.Children.Add(BulkUi.Caption(date.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)));
        row.Children.Add(text);
        var button = new Button { Content = action, VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, action + " " + label);
        button.Click += async (_, _) =>
        {
            if (_busy) return;
            _busy = true;
            try
            {
                await review();
            }
            finally
            {
                _busy = false;
            }
        };
        Grid.SetColumn(button, 1);
        row.Children.Add(button);
        return row;
    }

    /// <summary>Review an Undo/Redo of a bulk record: the notes that change
    /// and the skipped fields, then Apply.</summary>
    private async Task ReviewBulkAsync(Guid id, bool undo)
    {
        if (Content is not FrameworkElement element || !await _save("Couldn't review this change")) return;
        BulkPlan plan;
        try
        {
            plan = await Task.Run(() => BulkSnapshot.Load(_root, Vault.Scan(_root, (_, _) => { })).Transition(id, undo));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or VaultException)
        {
            _issue.Text = error.Message;
            return;
        }
        var panel = new StackPanel { Spacing = 8, MinWidth = 520 };
        foreach (var path in plan.ChangedNotes)
        {
            var (before, after) = plan.Text(path);
            panel.Children.Add(BulkUi.Difference(path + (plan.ChangedFields.TryGetValue(path, out var names) ? " — " + string.Join(", ", names) : string.Empty), before ?? string.Empty, after ?? string.Empty));
        }
        if (plan.ChangedNotes.Count == 0)
        {
            panel.Children.Add(BulkUi.Body("No note text changes."));
        }
        if (plan.Issues.Count > 0)
        {
            panel.Children.Add(BulkUi.Heading("Skipped"));
            foreach (var skipped in plan.Issues) panel.Children.Add(BulkUi.Caption(skipped.Path + ": " + skipped.Reason));
        }
        var issue = BulkUi.Error(string.Empty);
        panel.Children.Add(issue);
        var dialog = new ContentDialog
        {
            XamlRoot = element.XamlRoot,
            Title = plan.Label,
            Content = BulkUi.Scroll(panel, 480),
            PrimaryButtonText = plan.HasChanges ? "Apply" : string.Empty,
            CloseButtonText = plan.HasChanges ? "Cancel" : "Close",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = BulkUi.Theme,
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                await Task.Run(() => BulkActions.Apply(_root, plan));
                await _changed(plan.ChangedNotes, Array.Empty<string>(), new Dictionary<string, string>());
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
            {
                issue.Text = error.Message;
                args.Cancel = true;
                dialog.PrimaryButtonText = string.Empty;
            }
            finally
            {
                deferral.Complete();
            }
        };
        await dialog.ShowAsync();
        await LoadAsync();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
