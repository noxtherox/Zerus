using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zerus.App.Editor;

namespace Zerus.App;

/// <summary>
/// Closing a window (MacWorkspace <c>prepareToCloseWindow</c> through
/// MacWindowCloseGuard, which also covers quitting with the last window):
/// every close is cancelled first, then the window saves its open note and
/// its Links, Files and External Notes editors, and closes for real only
/// when nothing would be lost. It stays open while an operation is running,
/// when a save fails, while retained text (after an outside change) hasn't
/// been exported, or when an external note's draft can't be kept. Recovery
/// draft writes are flushed before the window (and with the last one, the
/// app) goes away.
/// </summary>
public sealed partial class MainWindow
{
    private const string FinishBeforeClosing = "Finish the current change before closing this window.";

    private int _busyOperations;
    private bool _preparingToClose;

    /// <summary>The Mac's <c>busy</c>/<c>preparingToClose</c> (its menu
    /// <c>locked</c> state): a vault operation is writing, the properties
    /// pane layout is saving, or the window is closing.</summary>
    private bool WindowBusy => _busyOperations > 0 || _paneSaving || _preparingToClose || _closingAfterSave;

    /// <summary>A dialog is open in this window (the Mac's <c>editorSheetActive</c>).</summary>
    private bool SheetOpen => Content?.XamlRoot is { } root && VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(popup => popup.Child is ContentDialog);

    /// <summary>Close Tab, Close Other Tabs and Ctrl+W are unavailable now.</summary>
    private bool TabsLocked => WindowBusy || SheetOpen;

    /// <summary>Marks the window busy until the returned scope is disposed
    /// (<c>using var busy = BeginBusy();</c>).</summary>
    private BusyScope BeginBusy()
    {
        _busyOperations++;
        return new BusyScope(this);
    }

    private sealed class BusyScope(MainWindow window) : IDisposable
    {
        private MainWindow? _window = window;

        public void Dispose()
        {
            if (_window is { } owner) owner._busyOperations--;
            _window = null;
        }
    }

    private async void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closingAfterSave)
        {
            return;
        }
        // Decided asynchronously; Close() below runs once it is safe.
        args.Cancel = true;
        if (_preparingToClose) return;
        if (WindowBusy || SheetOpen)
        {
            RefuseClose(FinishBeforeClosing);
            return;
        }
        // Closing the last main window quits Zerus (macOS applicationShouldTerminate):
        // active HTML downloads ask first, as do downloads this window's previews started.
        var quitting = App.OpenWindows.OfType<MainWindow>().All(window => ReferenceEquals(window, this));
        _preparingToClose = true;
        try
        {
            if (!await PrepareToCloseWindowAsync()) return;
            if (Links.HtmlDownloads.Blocks(AppWindow.Id, quitting) && !await Links.HtmlDownloads.ConfirmCloseAsync(Content.XamlRoot, AppWindow.Id, quitting))
            {
                return;
            }
            // Nothing may have changed while the downloads question was open.
            if (CloseRefusal() is { } changed)
            {
                RefuseClose(changed);
                return;
            }
        }
        finally
        {
            _preparingToClose = false;
        }
        _closingAfterSave = true;
        await CloseSessionAsync();
        foreach (var view in _specialViews.Values.ToList())
        {
            var close = view switch
            {
                Links.ExternalNotesView external => external.CloseAsync(),
                Links.LinksView links => links.CloseAsync(),
                Links.FilesView files => files.CloseAsync(),
                _ => null,
            };
            if (close is not null) await close;
        }
        PruneTabSessions(all: true);
        // MacNoteRecoveryStore.waitForCheckpoints: queued recovery drafts reach
        // the disk before the window (and with the last one, the process) ends.
        await Recovery.NoteDraftQueue.FlushAsync();
        Close();
    }

    /// <summary>Saves everything the window has open; false (with the
    /// reason shown) keeps the window open.</summary>
    private async Task<bool> PrepareToCloseWindowAsync()
    {
        var library = _library;
        if (_session is { DiskChange: null } session)
        {
            await session.SaveAsync();
        }
        foreach (var pane in OpenNotePanes())
        {
            if (pane.Session is { DiskChange: null } paneSession) await paneSession.SaveAsync();
        }
        foreach (var external in _specialViews.Values.OfType<Links.ExternalNotesView>().ToList())
        {
            if (await external.PrepareToCloseAsync() is { } kept)
            {
                RefuseClose(kept);
                return false;
            }
        }
        await Recovery.NoteDraftQueue.FlushAsync();
        if (!ReferenceEquals(library, _library))
        {
            RefuseClose(FinishBeforeClosing);
            return false;
        }
        if (CloseRefusal() is { } refusal)
        {
            RefuseClose(refusal);
            return false;
        }
        return true;
    }

    /// <summary>Why the window can't close now, or null: the open note (or a
    /// Links/Files note pane) has unsaved text, or retained text whose
    /// export is missing or out of date.</summary>
    private string? CloseRefusal()
    {
        if (_busyOperations > 0 || _paneSaving) return FinishBeforeClosing;
        var sessions = new List<NoteSession>();
        if (_session is { } open) sessions.Add(open);
        sessions.AddRange(OpenNotePanes().Select(pane => pane.Session).OfType<NoteSession>());
        foreach (var session in sessions)
        {
            if (session.DiskChange is not null)
            {
                if (session.RetainedExportReady) continue;
                return session.HasRetainedExport
                    ? "The exported copy changed or is unavailable. Export the retained text again before closing."
                    : $"The text of {session.RelativePath} was kept after an outside change. Use Export text… before closing this window.";
            }
            if (session.State is not SaveState.Saved || session.HasUnsavedChanges)
            {
                return $"Changes to {session.RelativePath} could not be saved, so this window stays open. Its draft is kept on this PC. {session.LastError}".TrimEnd();
            }
        }
        return null;
    }

    /// <summary>The note panes of this window's Links and Files views.</summary>
    private IEnumerable<Links.VaultNotePane> OpenNotePanes()
    {
        foreach (var view in _specialViews.Values.ToList())
        {
            var pane = view switch
            {
                Links.FilesView files => files.NotePane,
                Links.LinksView links => links.NotePane,
                _ => null,
            };
            if (pane is not null) yield return pane;
        }
    }

    private void RefuseClose(string message) =>
        ShowStatus(InfoBarSeverity.Warning, "This window stays open", message);

    /// <summary>Mac <c>closeTab</c> (<c>guard await save()</c>): the open
    /// note must save before its tab closes; retained text keeps its tab.</summary>
    private async Task<bool> SaveOpenNoteForTabCloseAsync()
    {
        if (_session is not { } session) return true;
        if (session.DiskChange is not null)
        {
            ShowStatus(InfoBarSeverity.Warning, "Export the retained text first", "This note's text was kept after an outside change. Use Export text…, then Use saved version or Close retained note, before closing its tab.");
            return false;
        }
        using (BeginBusy())
        {
            await session.SaveAsync();
        }
        if (session.State is SaveState.Saved && !session.HasUnsavedChanges) return true;
        ShowStatus(InfoBarSeverity.Error, $"Changes to {session.RelativePath} were not saved", $"The tab stays open; its draft is kept on this PC. {session.LastError}".TrimEnd());
        return false;
    }
}
