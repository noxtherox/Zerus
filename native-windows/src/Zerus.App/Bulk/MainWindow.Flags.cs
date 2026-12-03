using Microsoft.UI.Xaml.Controls;
using Zerus.App.Bulk;
using Zerus.Core;
using Zerus.Core.Bulk;

namespace Zerus.App;

/// <summary>
/// Pin, Unpin, Archive and Unarchive (MacWorkspace <c>flag</c>): one note
/// from its menu or a selection from the bulk bar, always through the bulk
/// planner so the change is recorded in Organization history
/// (<c>.zerus/native-bulk-history.json</c>) and can be undone there.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Pins or archives <paramref name="paths"/>. With
    /// <paramref name="report"/> (the bulk bar) a result message is shown; a
    /// single note's menu stays quiet unless something was skipped or failed,
    /// as on the Mac.</summary>
    private async Task FlagNotesAsync(List<string> paths, bool? pinned, bool? archived, bool report)
    {
        if (_library is not { } library || paths.Count == 0) return;
        var mutation = new BulkMutation(pinned, archived);
        using var busy = BeginBusy();
        if (!await SaveForBulkAsync("Couldn't " + mutation.Label.ToLowerInvariant())) return;
        try
        {
            var plan = await Task.Run(() =>
            {
                var snapshot = BulkSnapshot.Load(library.Root, Vault.Scan(library.Root, (_, _) => { }));
                var prepared = snapshot.Plan(paths, mutation);
                if (prepared.HasChanges) BulkActions.Apply(library.Root, prepared);
                return prepared;
            });
            await AfterBulkChangeAsync(plan.ChangedNotes, Array.Empty<string>(), null, report ? paths : null);
            var changed = plan.ChangedNotes.Count;
            var skipped = string.Join("\n", plan.Issues.Select(issue => issue.Path + ": " + issue.Reason));
            if (report || plan.Issues.Count > 0)
            {
                ShowStatus(plan.Issues.Count == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning, mutation.Label,
                    BulkUi.Plural(changed, "note updated.", "notes updated.") + (changed > 0 ? " Undo it in Organization history." : string.Empty) + (skipped.Length > 0 ? "\nSkipped:\n" + skipped : string.Empty));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or VaultException or System.Text.DecoderFallbackException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't " + mutation.Label.ToLowerInvariant(), error.Message);
        }
    }
}
