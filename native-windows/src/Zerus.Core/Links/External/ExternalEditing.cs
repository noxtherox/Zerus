using System.Runtime.InteropServices;
using Zerus.Core.Links.Files;

namespace Zerus.Core.Links.External;

/// <summary>What an external file's editor starts with (<c>MacExternalSession.init</c>).</summary>
/// <param name="Text">The text shown: an unsaved recovery draft, else the file.</param>
/// <param name="Dirty">The text differs from the file's bytes.</param>
/// <param name="Recovered">The text is a recovery draft's.</param>
/// <param name="Conflict">The draft was written against bytes the file no
/// longer has: saving is blocked until it is exported or the original is reloaded.</param>
/// <param name="Failure">The conflict's explanation.</param>
public sealed record ExternalOpening(string Text, bool Dirty, bool Recovered, bool Conflict, string? Failure);

/// <summary>The outcome of re-reading an open external file (<c>MacExternalSession.refresh</c>).</summary>
public enum ExternalRefresh
{
    /// <summary>The file is unchanged.</summary>
    None,
    /// <summary>The file changed and the editor has no unsaved text: show the new file.</summary>
    Reload,
    /// <summary>The file changed while the editor has unsaved text: keep it, block saving.</summary>
    Conflict,
}

/// <summary>
/// The editing rules of an External Notes file shared by every editor that
/// opens one (native-macos MacExternalNotes.swift <c>MacExternalSession</c>):
/// a kept recovery draft opens in the editor, a draft whose original changed
/// meanwhile is a conflict, an open file is re-read periodically, and a
/// conflicted draft keeps its original baseline.
/// </summary>
public static class ExternalEditing
{
    /// <summary>MacExternalNotesView re-reads the open file every 8 seconds.</summary>
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(8);

    public const string RecoveredConflict = "The original changed while this draft was closed. Your recovered draft is kept. Export it before reloading the original.";

    public const string ChangedElsewhere = "The original changed or was replaced in another editor. Your draft is kept. Export it before reloading.";

    public const string ConflictRetry = "The original changed. Export this draft or explicitly reload the current file before saving.";

    /// <summary><c>MacExternalSession.init</c>.</summary>
    public static ExternalOpening Open(ExternalSnapshot snapshot, ExternalDraft? draft)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var recovered = draft is { HasUnsavedChanges: true } && draft.NoteId == snapshot.Entry.Id;
        var text = recovered ? draft!.Content : snapshot.Content;
        var dirty = !snapshot.Encoded(text).AsSpan().SequenceEqual(snapshot.Bytes);
        var conflict = dirty && draft is not null && recovered && !draft.Baseline.AsSpan().SequenceEqual(snapshot.Bytes);
        return new ExternalOpening(text, dirty, recovered, conflict, conflict ? RecoveredConflict : null);
    }

    /// <summary><c>refreshAccepted</c>: what to do with <paramref name="current"/>
    /// (just re-read) while the editor shows <paramref name="shown"/>.</summary>
    public static ExternalRefresh Refresh(ExternalSnapshot shown, ExternalSnapshot current, bool dirty)
    {
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(current);
        if (current.Bytes.AsSpan().SequenceEqual(shown.Bytes) && string.Equals(current.Path, shown.Path, StringComparison.OrdinalIgnoreCase)) return ExternalRefresh.None;
        return dirty ? ExternalRefresh.Conflict : ExternalRefresh.Reload;
    }

    /// <summary><c>keepDraft</c>'s baseline: a conflicted draft keeps the bytes
    /// it was written against, so it stays a conflict after reopening.</summary>
    public static byte[] DraftBaseline(ExternalSnapshot snapshot, ExternalDraft? draft, bool conflict)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return conflict && draft is not null && draft.NoteId == snapshot.Entry.Id ? draft.Baseline : snapshot.Bytes;
    }

    /// <summary>The bytes a recovery draft exports as: its text with the
    /// byte-order mark its baseline (the original) had.</summary>
    public static byte[] Encoded(ExternalDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var body = NoteEdit.Utf8.GetBytes(draft.Content);
        var bom = draft.Baseline.Length >= 3 && draft.Baseline[0] == 0xEF && draft.Baseline[1] == 0xBB && draft.Baseline[2] == 0xBF;
        return bom ? [0xEF, 0xBB, 0xBF, .. body] : body;
    }
}

/// <summary>
/// Export draft… (<c>MacExternalDraftExport</c>): a copy of the exact
/// encoded Markdown (byte-order mark kept) in a separate file. The original,
/// any alias of it (link or hard link) and the private recovery folder are
/// refused, and the written copy is read back and compared before it counts.
/// </summary>
public static partial class ExternalDraftExport
{
    public const string Protected = "Export to a separate Markdown file outside the original and private recovery folder.";

    public const string Alias = "This destination refers to the original file. Choose a different export file.";

    public const string Unverified = "The exported copy could not be verified. Keep this editor open and export the draft again.";

    /// <summary>Writes <paramref name="bytes"/> to <paramref name="target"/>
    /// and verifies it; throws <see cref="NoteOperationException"/> to refuse.</summary>
    public static void Create(byte[] bytes, string target, string original, string privateDirectory)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        Validate(target, original, privateDirectory);
        VaultTransaction.WriteAtomic(Path.GetFullPath(target), bytes);
        Validate(target, original, privateDirectory);
        if (!Matches(target, bytes)) throw new NoteOperationException(Unverified);
    }

    /// <summary>Whether the export still holds exactly <paramref name="bytes"/>
    /// as a regular file (not a link).</summary>
    public static bool Matches(string target, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        try
        {
            var info = new FileInfo(target);
            if (!info.Exists || info.LinkTarget is not null || info.Length != bytes.Length) return false;
            return File.ReadAllBytes(info.FullName).AsSpan().SequenceEqual(bytes);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void Validate(string target, string original, string privateDirectory)
    {
        var path = FileMappings.CanonicalPath(target);
        var directory = FileMappings.CanonicalPath(privateDirectory);
        if (string.Equals(path, FileMappings.CanonicalPath(original), StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || string.Equals(path, directory, StringComparison.OrdinalIgnoreCase))
        {
            throw new NoteOperationException(Protected);
        }
        if (Identity(original) is { } source && Identity(target) is { } destination && source == destination)
        {
            throw new NoteOperationException(Alias);
        }
    }

    /// <summary>The file's volume and index (<c>fileResourceIdentifier</c>),
    /// which a hard link shares; null when unavailable.</summary>
    internal static (uint Volume, ulong Index)? Identity(string path)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(path)) return null;
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return GetFileInformationByHandle(handle.DangerousGetHandle(), out var info) != 0
                ? (info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow)
                : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint FileAttributes;
        // FILETIMEs are two DWORDs each (4-byte aligned, unlike ulong).
        public uint CreationLow, CreationHigh;
        public uint AccessLow, AccessHigh;
        public uint WriteLow, WriteHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

#pragma warning disable SYSLIB1054 // Blittable signature: no marshalling code is generated.
    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetFileInformationByHandle(IntPtr file, out FileInformation information);
#pragma warning restore SYSLIB1054
}
