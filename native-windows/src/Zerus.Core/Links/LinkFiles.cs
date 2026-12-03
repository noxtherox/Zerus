using System.Text;

namespace Zerus.Core.Links;

/// <summary>Shared vault helpers for saved links and file notes: the Apple
/// scan (<c>VaultFiles.scan</c>), its path inventory and transaction reads.</summary>
internal static class LinkFiles
{
    private static readonly UTF8Encoding Strict = new(false, true);

    /// <summary>Every note the Apple scan reads (Trash, <c>.zerus/links</c>
    /// and <c>.zerus/files</c> included). Files that are not UTF-8 are
    /// skipped, as the Apple scan skips them.</summary>
    public static List<AppleNote> Scan(string root)
    {
        var notes = new List<AppleNote>();
        foreach (var path in FolderOperations.NotePaths(root))
        {
            if (Decode(File.ReadAllBytes(VaultTransaction.Full(root, path))) is { } text)
            {
                notes.Add(new AppleNote(path, text));
            }
        }
        return notes;
    }

    public static SortedSet<string> Inventory(string root) => FolderOperations.NotePaths(root);

    public static string? Decode(byte[] bytes)
    {
        try
        {
            return Strict.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    public static byte[] Bytes(string text) => NoteEdit.Utf8.GetBytes(text);

    public static byte[]? Read(string root, string path) => VaultTransaction.Existing(VaultTransaction.Full(root, path));

    /// <summary>Read dependencies for every scanned note, with
    /// <paramref name="replace"/> supplying new text for some paths.</summary>
    public static List<FileChange> Reads(IEnumerable<AppleNote> notes, Func<AppleNote, string?>? replace = null) =>
        notes.Select(note =>
        {
            var before = Bytes(note.Content);
            var after = replace?.Invoke(note) is { } text ? Bytes(text) : before;
            return new FileChange(note.Path, before, after);
        }).ToList();

    /// <summary>Runs a transaction (with the saved-link index and automatic
    /// history for rewritten notes, as <c>applyTransaction</c>) that refuses
    /// when notes were added or removed since <paramref name="inventory"/>.</summary>
    public static void Apply(string root, List<FileChange> changes, SortedSet<string> inventory, string changedMessage)
    {
        var prepared = SavedLinks.IncludingIndex(root, changes);
        VaultTransaction.ApplyRecordingHistory(root, prepared, () =>
        {
            if (!Inventory(root).SetEquals(inventory))
            {
                throw new NoteOperationException(changedMessage);
            }
        });
    }

    /// <summary>A UUID string as the Apple apps write it (lowercase).</summary>
    public static string NewId() => Guid.NewGuid().ToString("D");
}
