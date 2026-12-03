using Microsoft.UI.Dispatching;
using Zerus.Core;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>
/// A session over text that is not a vault note (an external Markdown
/// file): saves go through a caller-supplied writer, which throws
/// <see cref="NoteOperationException"/> to refuse (the file changed
/// elsewhere), leaving the session in <see cref="SaveState.Conflict"/>.
/// No vault history is recorded and <see cref="Saved"/> is not raised.
/// </summary>
public sealed partial class NoteSession
{
    private Func<string, Task>? _externalWrite;

    /// <summary>Opens <paramref name="content"/> for editing; images resolve
    /// against <paramref name="folder"/>.</summary>
    internal static NoteSession ForExternal(string folder, string name, string content, Func<string, Task> write, DispatcherQueue dispatcher) =>
        new(folder, name, Path.Combine(folder, name), content, dispatcher) { _externalWrite = write };

    /// <summary>Whether this session edits an external file.</summary>
    internal bool IsExternal => _externalWrite is not null;

    /// <summary>The external file's project folder (MacExternalImages): local
    /// images preview only through it, confined to its root.</summary>
    internal Zerus.Core.Links.External.ExternalProject? Project { get; set; }

    /// <summary>The file a local image reference of an external note names,
    /// or null without a project folder or outside it.</summary>
    internal string? ExternalImagePath(string reference)
    {
        if (Project is not { } project) return null;
        try
        {
            return project.Location(reference);
        }
        catch (Exception error) when (error is NoteOperationException or ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Copies an image or attachment for this note and returns its
    /// encoded reference: the vault's <c>assets/</c> for a note, the project
    /// folder's <c>assets/</c> for an external file (MacMarkdown paste with
    /// <c>project.importFragment</c>), refused without a project folder.</summary>
    internal string ImportAsset(string name, byte[] bytes)
    {
        if (!IsExternal) return NoteOperations.EncodedPath(NoteOperations.ImportAsset(Root, name, bytes));
        return Project is { } project
            ? project.ImportAsset(name, bytes)
            : throw new NoteOperationException("Choose this file’s project folder before adding images, or paste into a vault note. Your text is unchanged.");
    }

    /// <summary>Raised on the UI thread after the external writer succeeded.</summary>
    internal event EventHandler? ExternalSaved;

    /// <summary>Whether the text differs from <paramref name="baseline"/>.</summary>
    internal bool DiffersFrom(string baseline) => !string.Equals(Document.Serialize(), baseline, StringComparison.Ordinal);

    /// <summary>Raised on every edit of an external file, so its recovery
    /// draft is kept even while saving is blocked (MacExternalSession
    /// <c>changeContent</c> keeps the draft before each save).</summary>
    internal event EventHandler? ExternalEdited;

    private void RaiseExternalEdited() => ExternalEdited?.Invoke(this, EventArgs.Empty);

    /// <summary>Shows a kept recovery draft instead of the file
    /// (<c>MacExternalSession.init</c>) without saving it yet; with
    /// <paramref name="conflict"/> saving stays blocked until the draft is
    /// exported or the original reloaded.</summary>
    internal void LoadRecovered(string text, string? conflict)
    {
        _timer.Stop();
        Document = BlockDocument.Parse(text);
        if (conflict is not null)
        {
            LastError = conflict;
            SetState(SaveState.Conflict);
        }
        else
        {
            SetState(HasUnsavedChanges ? SaveState.Pending : SaveState.Saved);
        }
    }

    /// <summary>Shows the file's new text after it changed elsewhere while
    /// nothing was unsaved (<c>refreshAccepted</c>), or after an explicit reload.</summary>
    internal void ResetExternal(string content)
    {
        _timer.Stop();
        _savedContent = content;
        _savedEditor = content;
        _revision = Metadata.ContentRevision(content);
        Document = BlockDocument.Parse(content);
        LastError = null;
        SetState(SaveState.Saved);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Unsaved text, a save in flight, or a blocked save.</summary>
    internal bool ExternalDirty => HasUnsavedChanges || State is SaveState.Pending or SaveState.Saving or SaveState.Conflict or SaveState.Failed;

    /// <summary>Replaces the text (restoring a recovery draft) as an unsaved edit.</summary>
    internal void ReplaceText(string content)
    {
        Document = BlockDocument.Parse(content);
        if (State == SaveState.Conflict) SetState(SaveState.Pending);
        MarkChanged();
    }

    private async Task SaveExternalAsync(string content)
    {
        try
        {
            await _externalWrite!(content).ConfigureAwait(true);
            _savedContent = content;
            _savedEditor = content;
            _revision = Metadata.ContentRevision(content);
            LastError = null;
            SetState(HasUnsavedChanges ? SaveState.Pending : SaveState.Saved);
            if (State == SaveState.Pending) _timer.Start();
            ExternalSaved?.Invoke(this, EventArgs.Empty);
        }
        catch (NoteOperationException error)
        {
            LastError = error.Message;
            SetState(SaveState.Conflict);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LastError = error.Message;
            SetState(SaveState.Failed);
            _timer.Start();
        }
    }
}
