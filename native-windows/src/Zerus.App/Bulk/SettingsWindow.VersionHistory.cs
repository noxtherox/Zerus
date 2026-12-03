using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Bulk;
using Zerus.Core;
using Zerus.Core.Bulk;
using Zerus.Core.History;

namespace Zerus.App;

/// <summary>
/// Settings › Version history (macOS MacHistoryManagementView, Vault
/// settings): automatic history on/off and the checkpoint limit
/// (<c>.zerus/history-settings.json</c>), unused image cleanup and clearing
/// a note's or the whole vault's history, each applied after a review
/// through <see cref="HistoryMaintenance"/>.
/// </summary>
internal sealed partial class SettingsWindow
{
    /// <summary>The open note of the most recently active window, for
    /// "Clear history for this note".</summary>
    public static Func<string?>? CurrentNotePath { get; set; }

    private static void BuildVersionHistory(StackPanel panel)
    {
        Header(panel, "Version history");
        if (Vault?.Invoke() is not { } vault)
        {
            panel.Children.Add(Caption("Open a vault to manage its version history."));
            return;
        }
        var root = vault.Root;
        var body = new StackPanel { Spacing = 12 };
        panel.Children.Add(body);
        _ = LoadVersionHistoryAsync(body, root);
    }

    private static string? TypedText(DependencyObject parent)
    {
        for (var index = 0; index < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, index);
            if (child is TextBox box) return box.Text;
            if (TypedText(child) is { } text) return text;
        }
        return null;
    }

    private static async Task LoadVersionHistoryAsync(StackPanel body, string root)
    {
        body.Children.Clear();
        body.Children.Add(new ProgressRing { IsActive = true, HorizontalAlignment = HorizontalAlignment.Left });
        HistoryOverview overview;
        var notePath = CurrentNotePath?.Invoke();
        var noteHistory = false;
        try
        {
            overview = await Task.Run(() => HistoryManagement.Overview(root));
            if (notePath is not null) noteHistory = await Task.Run(() => HistoryManagement.HasNoteHistory(root, notePath));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HistoryException or NoteOperationException)
        {
            body.Children.Clear();
            body.Children.Add(BulkUi.Error(error.Message));
            var retry = new Button { Content = "Retry" };
            retry.Click += async (_, _) => await LoadVersionHistoryAsync(body, root);
            body.Children.Add(retry);
            return;
        }
        body.Children.Clear();
        body.Children.Add(BulkUi.Heading(Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar))));
        var metrics = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 30 };
        foreach (var (title, value) in new[] { ("Versions", overview.Versions), ("Kept", overview.Kept), ("Saved images", overview.Images) })
        {
            var metric = new StackPanel();
            metric.Children.Add(new TextBlock { Text = value.ToString("N0", CultureInfo.CurrentCulture), Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
            metric.Children.Add(BulkUi.Caption(title));
            metrics.Children.Add(metric);
        }
        body.Children.Add(metrics);

        var enabled = new ToggleSwitch { Header = "Automatic history", IsOn = overview.Settings.Enabled };
        var unlimited = new CheckBox { Content = "Unlimited checkpoints", IsChecked = overview.Settings.CheckpointLimit is null };
        var limit = new NumberBox
        {
            Header = "Checkpoint limit",
            Minimum = 1,
            Maximum = 100,
            Value = overview.Settings.CheckpointLimit ?? 10,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            Width = 180,
            HorizontalAlignment = HorizontalAlignment.Left,
            IsEnabled = overview.Settings.CheckpointLimit is not null,
        };
        unlimited.Click += (_, _) => limit.IsEnabled = unlimited.IsChecked != true;
        body.Children.Add(enabled);
        body.Children.Add(unlimited);
        body.Children.Add(limit);
        body.Children.Add(BulkUi.Caption("Applies to this vault. Each checkpoint includes the changes saved after it. Kept versions and incomplete history stay protected from automatic pruning. A lower limit can remove older versions immediately; review the affected files before saving."));
        var issue = BulkUi.Error(string.Empty);
        var notice = BulkUi.Caption(string.Empty);

        Button Action(string text, Func<HistoryMaintenancePlan> prepare, string heading)
        {
            var button = new Button { Content = text };
            button.Click += async (_, _) =>
            {
                issue.Text = notice.Text = string.Empty;
                try
                {
                    var (plan, drafts, refusal) = await PrepareHistoryAsync(root, prepare);
                    if (refusal is not null)
                    {
                        issue.Text = refusal;
                        return;
                    }
                    if (await ReviewHistoryAsync(button.XamlRoot, root, plan!, heading, drafts!))
                    {
                        await LoadVersionHistoryAsync(body, root);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or HistoryException or NoteOperationException)
                {
                    issue.Text = error.Message;
                }
            };
            return button;
        }

        // The settings plan reads the controls on the UI thread first.
        var review = new Button { Content = "Review settings…" };
        review.Click += async (_, _) =>
        {
            issue.Text = notice.Text = string.Empty;
            var on = enabled.IsOn;
            // NumberBox commits typed text only on Enter or focus loss; use what is typed.
            var typed = TypedText(limit);
            var value = typed is null ? limit.Value : double.TryParse(typed, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out var parsed) ? parsed : double.NaN;
            int? checkpoints = unlimited.IsChecked == true ? null : double.IsNaN(value) ? -1 : (int)Math.Round(value);
            if (checkpoints is < 1 or > 100)
            {
                issue.Text = "Enter a checkpoint limit from 1 to 100, or choose Unlimited.";
                return;
            }
            if (on == overview.Settings.Enabled && checkpoints == overview.Settings.CheckpointLimit)
            {
                notice.Text = "These are the current settings.";
                return;
            }
            try
            {
                var (plan, drafts, refusal) = await PrepareHistoryAsync(root, () => HistoryMaintenance.PrepareSettings(root, on, checkpoints));
                if (refusal is not null)
                {
                    issue.Text = refusal;
                    return;
                }
                var heading = "Automatic history: " + (on ? "On" : "Off") + " · " + (checkpoints is { } count ? BulkUi.Plural(count, "checkpoint", "checkpoints") : "Unlimited checkpoints");
                if (await ReviewHistoryAsync(review.XamlRoot, root, plan!, heading, drafts!))
                {
                    await LoadVersionHistoryAsync(body, root);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or HistoryException or NoteOperationException)
            {
                issue.Text = error.Message;
            }
        };
        body.Children.Add(review);
        body.Children.Add(new MenuFlyoutSeparator());
        body.Children.Add(Action("Review unused image cleanup…", () => HistoryMaintenance.PrepareCleanup(root), "Remove unused history image files"));
        if (notePath is not null && noteHistory)
        {
            var title = NoteOperations.AppleTitle(notePath, VaultFiles.ReadText(Path.Combine(root, notePath.Replace('/', Path.DirectorySeparatorChar))));
            body.Children.Add(Action($"Review clearing history for “{title}”…", () => HistoryMaintenance.PrepareClearNote(root, notePath), "Clear this note’s automatic and kept history"));
        }
        var clearAll = Action("Review clearing all history…", () => HistoryMaintenance.PrepareClearAll(root), "Clear automatic and kept history across this vault");
        clearAll.IsEnabled = overview.Versions > 0 || overview.Images > 0;
        body.Children.Add(clearAll);
        body.Children.Add(BulkUi.Caption("Clearing removes automatic and kept versions, including history for deleted or missing notes. Current notes and deliberate revisions stay in place. Saved images are deleted only when surviving data no longer references them."));
        if (overview.Problems.Count > 0)
        {
            body.Children.Add(BulkUi.Heading("Preserved data"));
            foreach (var problem in overview.Problems) body.Children.Add(BulkUi.Caption(problem));
        }
        var refresh = new Button { Content = "Refresh" };
        refresh.Click += async (_, _) => await LoadVersionHistoryAsync(body, root);
        body.Children.Add(refresh);
        body.Children.Add(notice);
        body.Children.Add(issue);
    }

    /// <summary>MacWorkspace <c>historyManagementSnapshot</c> and
    /// <c>prepareHistoryManagement</c>: saves the vault's open notes, captures
    /// this PC's recovery drafts, prepares the plan and protects the images
    /// the drafts name. Returns the Mac's refusal instead when a note can't be
    /// saved or the vault is busy.</summary>
    private static async Task<(HistoryMaintenancePlan? Plan, IReadOnlyDictionary<string, byte[]>? Drafts, string? Refusal)> PrepareHistoryAsync(string root, Func<HistoryMaintenancePlan> prepare)
    {
        if (await MainWindow.SaveForHistoryManagementAsync(root) is { } refusal) return (null, null, refusal);
        var drafts = await MainWindow.CaptureHistoryDraftsAsync();
        var plan = await Task.Run(() => HistoryMaintenance.ProtectDrafts(prepare(), drafts));
        if (MainWindow.HistoryManagementHeld(root) is { } held) return (null, null, held);
        return (plan, drafts, null);
    }

    /// <summary>The review sheet: counts, space freed, every removed
    /// version and image; deletions need a second confirmation. Applying
    /// is refused when a note became unsaved or this PC's recovery drafts
    /// changed since <paramref name="drafts"/> were captured.</summary>
    private static async Task<bool> ReviewHistoryAsync(XamlRoot xamlRoot, string root, HistoryMaintenancePlan plan, string heading, IReadOnlyDictionary<string, byte[]> drafts)
    {
        var deletes = plan.RemovedRecords.Count > 0 || plan.RemovedBlobs.Count > 0;
        var panel = new StackPanel { Spacing = 8, MinWidth = 520 };
        panel.Children.Add(BulkUi.Heading(heading));
        panel.Children.Add(BulkUi.Body($"{BulkUi.Plural(plan.RemovedRecords.Count, "version", "versions")} · {BulkUi.Plural(plan.KeptRemoved, "kept version", "kept versions")} · {BulkUi.Plural(plan.RemovedBlobs.Count, "unused image", "unused images")} to delete"));
        panel.Children.Add(BulkUi.Caption("Space to free: " + Bytes(plan.BytesRemoved)));
        if (deletes) panel.Children.Add(BulkUi.Error("Deletion cannot be undone. Review the affected versions and protected data below."));
        else if (!plan.HasChanges) panel.Children.Add(BulkUi.Caption("Nothing to remove. Saved images remain used or protected."));
        foreach (var removal in HistoryManagement.Removals(plan).Take(500))
        {
            panel.Children.Add(BulkUi.Body(removal.Title + (removal.Kept ? " · kept" : string.Empty)));
            if (removal.Label is not null)
            {
                var when = DateTimeOffset.TryParse(removal.Timestamp, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var time)
                    ? Models.DateDisplay.DayTime(time.ToLocalTime()) : removal.Timestamp;
                panel.Children.Add(BulkUi.Caption(when is null ? removal.Label : removal.Label + " · " + when));
            }
            panel.Children.Add(BulkUi.Caption(removal.Path, 0.55));
        }
        if (plan.RemovedBlobs.Count > 0)
        {
            panel.Children.Add(BulkUi.Heading("Unused image files"));
            foreach (var blob in plan.RemovedBlobs.Take(500)) panel.Children.Add(BulkUi.Caption(blob, 0.55));
        }
        if (plan.Warnings.Count > 0)
        {
            panel.Children.Add(BulkUi.Heading("Preserved data and warnings"));
            foreach (var warning in plan.Warnings) panel.Children.Add(BulkUi.Caption(warning));
        }
        var issue = BulkUi.Error(string.Empty);
        panel.Children.Add(issue);
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Review history changes",
            Content = BulkUi.Scroll(panel, 480),
            PrimaryButtonText = plan.HasChanges ? deletes ? "Delete reviewed history…" : "Apply settings" : string.Empty,
            CloseButtonText = plan.HasChanges ? "Cancel" : "Close",
            DefaultButton = deletes ? ContentDialogButton.Close : ContentDialogButton.Primary,
            RequestedTheme = BulkUi.Theme,
        };
        var confirmed = !deletes;
        var applied = false;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            if (!confirmed)
            {
                // Second step, like the Mac's confirmation dialog.
                args.Cancel = true;
                confirmed = true;
                dialog.Title = "Permanently delete the reviewed history?";
                dialog.PrimaryButtonText = "Delete reviewed history";
                issue.Text = $"{BulkUi.Plural(plan.RemovedRecords.Count, "version", "versions")} ({plan.KeptRemoved} kept) and {BulkUi.Plural(plan.RemovedBlobs.Count, "unused image", "unused images")} will be deleted. This cannot be undone.";
                return;
            }
            var deferral = args.GetDeferral();
            try
            {
                if (MainWindow.HistoryManagementHeld(root) is { } held) throw new HistoryException(held);
                if (!HistoryMaintenance.SameDrafts(drafts, await MainWindow.CaptureHistoryDraftsAsync()))
                {
                    throw new HistoryException("Recovery drafts on this PC changed after review. No history files were removed; refresh the review.");
                }
                await Task.Run(() => HistoryMaintenance.Apply(root, plan));
                applied = true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or HistoryException or NoteOperationException)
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

    private static string Bytes(long count) => count switch
    {
        < 1024 => count.ToString(CultureInfo.CurrentCulture) + " bytes",
        < 1024 * 1024 => (count / 1024.0).ToString("0.#", CultureInfo.CurrentCulture) + " KB",
        _ => (count / (1024.0 * 1024)).ToString("0.#", CultureInfo.CurrentCulture) + " MB",
    };
}
