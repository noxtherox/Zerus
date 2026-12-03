using Zerus.App.Recovery;
using Microsoft.UI.Dispatching;
using Zerus.Core;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

public enum SaveState
{
    Saved,
    Pending,
    Saving,
    Conflict,
    Failed,
}

/// <summary>
/// One note open for editing. Saves are debounced, written off the UI thread
/// through <see cref="NoteEdit.AtomicWrite"/>, and refuse to overwrite a file
/// that changed on disk since it was read (<see cref="SaveState.Conflict"/>).
/// </summary>
public sealed partial class NoteSession : IDisposable
{
    // ZERUS_TEST_SAVE_DELAY (seconds, UI automation only) holds edits unsaved so
    // outside-change scenarios can be scripted.
    private static readonly TimeSpan SaveDelay = App.Automation && double.TryParse(Environment.GetEnvironmentVariable("ZERUS_TEST_SAVE_DELAY"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
        ? TimeSpan.FromSeconds(seconds)
        : TimeSpan.FromMilliseconds(700);

    private readonly DispatcherQueueTimer _timer;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private string _savedContent;
    private string _revision;

    private NoteSession(string root, string relativePath, string absolutePath, string content, DispatcherQueue dispatcher)
    {
        Root = root;
        RelativePath = relativePath;
        AbsolutePath = absolutePath;
        _savedContent = content;
        _savedEditor = content;
        _revision = Metadata.ContentRevision(content);
        Document = BlockDocument.Parse(content);
        _timer = dispatcher.CreateTimer();
        _timer.Interval = SaveDelay;
        _timer.IsRepeating = false;
        _timer.Tick += async (_, _) => await SaveAsync();
    }

    public string Root { get; }
    public string RelativePath { get; }
    public string AbsolutePath { get; }
    public BlockDocument Document { get; private set; }
    public SaveState State { get; private set; } = SaveState.Saved;
    public string? LastError { get; private set; }
    /// <summary>The revision of the file as last read or written by this session.</summary>
    public string Revision => _revision;

    /// <summary>The file changed or disappeared on disk while there are
    /// unsaved edits: stop saving and let the user choose.</summary>
    public void MarkExternalChange(string message)
    {
        _timer.Stop();
        LastError = message;
        SetState(SaveState.Conflict);
        TrackDraft();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool HasUnsavedChanges => !string.Equals(Document.Serialize(), _savedEditor, StringComparison.Ordinal);

    /// <summary>Raised on the UI thread whenever <see cref="State"/> changes.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Raised on the UI thread after a successful write, with the saved note.</summary>
    public event EventHandler<ScannedNote>? Saved;

    /// <summary>Reads the note fresh from disk (the scan may be stale).
    /// <paramref name="draftOwner"/> is the opening window's recovery-draft owner.</summary>
    public static async Task<NoteSession> OpenAsync(string root, string relativePath, DispatcherQueue dispatcher, string? draftOwner = null)
    {
        var absolute = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        var content = await VaultFiles.ReadTextAsync(absolute).ConfigureAwait(true);
        var session = new NoteSession(root, relativePath, absolute, content, dispatcher);
        session.AdoptSavedLinkView();
        session.UseDraftOwner(draftOwner);
        await session.ResumeDraftAsync().ConfigureAwait(true);
        return session;
    }

    /// <summary>Call after every edit to the document.</summary>
    public void MarkChanged()
    {
        // A note in the Trash is read-only (MacWorkspaceView editable: !note.trashed).
        if (ReadOnly) return;
        // An edit to a recovered draft saves like any other edit.
        RecoveredUnsaved = false;
        if (IsExternal) RaiseExternalEdited();
        if (State == SaveState.Conflict)
        {
            // Retained text keeps its recovery draft current; a new edit also
            // invalidates an earlier export (the banner re-checks it).
            TrackDraft();
            StateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        SetState(HasUnsavedChanges ? SaveState.Pending : SaveState.Saved);
        _timer.Stop();
        if (State == SaveState.Pending)
        {
            _timer.Start();
        }
        TrackDraft();
    }

    /// <summary>Writes pending changes now (note switch, window close). Never
    /// writes over an outside change: retained text stays in the editor until
    /// it is exported (<see cref="DiskChange"/>).</summary>
    public async Task SaveAsync()
    {
        _timer.Stop();
        if (State == SaveState.Conflict || ReadOnly)
        {
            return;
        }
        await _writeLock.WaitAsync().ConfigureAwait(true);
        try
        {
            var edited = Document.Serialize();
            if (string.Equals(edited, _savedEditor, StringComparison.Ordinal))
            {
                SetState(SaveState.Saved);
                return;
            }
            string content;
            try
            {
                content = DiskText(edited, strict: true);
            }
            catch (NoteOperationException error)
            {
                LastError = error.Message;
                SetState(SaveState.Failed);
                TrackDraft();
                return;
            }
            SetState(SaveState.Saving);
            if (_externalWrite is not null)
            {
                await SaveExternalAsync(content).ConfigureAwait(true);
                return;
            }
            var expected = _revision;
            try
            {
                var root = Root;
                var relative = RelativePath;
                _revision = await Task.Run(() =>
                {
                    // Record version history like the Apple apps (.zerus/history), so
                    // edits made here appear in Version History on every device.
                    var (revision, history) = Zerus.Core.History.NoteHistory.SaveNote(root, relative, content, expected);
                    if (history.Skipped is { } reason) App.Log(new IOException($"History not recorded for {relative}: {reason}"));
                    return revision;
                }).ConfigureAwait(true);
                _savedContent = content;
                _savedEditor = edited;
                LastError = null;
                RecoveredUnsaved = false;
                SetState(HasUnsavedChanges ? SaveState.Pending : SaveState.Saved);
                TrackDraft();
                if (State == SaveState.Pending)
                {
                    _timer.Start();
                }
                Saved?.Invoke(this, Vault.ReadNote(Root, RelativePath));
            }
            catch (EditException error) when (error.Kind == EditErrorKind.Conflict)
            {
                // The file changed since it was read: keep the text (MacNoteDiskChange.modified).
                if (DiskChange is null) DiskChange = NoteDiskChange.Modified;
                LastError = DiskChangeMessage;
                SetState(SaveState.Conflict);
                TrackDraft();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                LastError = error.Message;
                SetState(SaveState.Failed);
                _timer.Start();
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Discards local edits and loads the file as it is on disk now.</summary>
    public async Task ReloadAsync()
    {
        _timer.Stop();
        // Discarding unsaved text keeps its recovery draft for review.
        var keepDraft = HasUnsavedChanges;
        var content = await VaultFiles.ReadTextAsync(AbsolutePath).ConfigureAwait(true);
        _savedContent = content;
        _savedEditor = content;
        _revision = Metadata.ContentRevision(content);
        Document = BlockDocument.Parse(content);
        if (!IsExternal) AdoptSavedLinkView();
        LastError = null;
        ClearRetained();
        SetState(SaveState.Saved);
        RecoveredUnsaved = false;
        if (keepDraft && KeepsDrafts) NoteDraftQueue.Retire(Root, RelativePath, DraftOwner);
        else TrackDraft();
    }

    private void SetState(SaveState state)
    {
        if (State == state)
        {
            return;
        }
        State = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _timer.Stop();
        _writeLock.Dispose();
    }
}
