using System.Text.RegularExpressions;

namespace Zerus.Core.History;

/// <summary>
/// Read-only port of the deliberate revisions in
/// <c>.zerus/revisions/notes/&lt;id&gt;/index.json</c> (<c>NativeRevisionIndex</c>
/// and <c>NativeRevisionSnapshot.content(for:)</c> in
/// native-ios/Sources/NativeRevisions.swift). Creating, promoting and
/// trashing revisions is <see cref="RevisionEditing"/>.
/// </summary>
internal static partial class HistoryRevisions
{
    private const string TokenKey = "zerus-revision-transaction";
    private static readonly string[] FileKeys = ["zerus-file-id", "zerus-file-name", "zerus-file-kind", "zerus-file-location", "zerus-file-path", "zerus-file-managed", "zerus-attachments"];

    public static List<HistoryEntry> Load(string root, AppleNote note, out string? issue)
    {
        issue = null;
        try
        {
            var id = note.StableId;
            if (id is not null && !HistoryText.Identity(id))
            {
                throw new HistoryException("The note has an unsupported revision identity. Its original data is preserved.");
            }
            byte[]? stored = null;
            if (id is not null)
            {
                var directory = ".zerus/revisions/notes/" + id;
                if (HistoryFiles.Read(root, directory + "/pending.json") is not null)
                {
                    // revisionSnapshot: finish or roll back an interrupted web
                    // commit by the live note before reading the index.
                    try
                    {
                        VaultTransaction.RecoverPending(root);
                        RevisionEditing.RecoverWebRevision(root, note, id);
                    }
                    catch (NoteOperationException error)
                    {
                        throw new HistoryException(error.Message);
                    }
                }
                stored = HistoryFiles.Read(root, directory + "/index.json");
            }
            if (stored is null)
            {
                if (note.Property(TokenKey) is not null)
                {
                    throw new HistoryException("This note’s revision folder has not arrived. Sync or restore .zerus/revisions, then retry.");
                }
                var modified = File.GetLastWriteTimeUtc(HistoryFiles.Full(root, note.Path));
                return [new HistoryEntry
                {
                    Kind = HistoryEntryKind.Revision, NotePath = note.Path, Id = "initial", Number = 1, Current = true,
                    Timestamp = HistoryText.Timestamp(new DateTimeOffset(modified, TimeSpan.Zero)), Date = new DateTimeOffset(modified, TimeSpan.Zero),
                    Content = note.Content,
                }];
            }
            var index = Parse(stored, id!);
            if (index.Object.GetValueOrDefault("commitToken") is string token && token != note.Property(TokenKey))
            {
                throw new HistoryException("The note and its revisions are still syncing. Wait for both files, then retry.");
            }
            var result = new List<HistoryEntry>();
            foreach (var row in index.Rows.Where(row => row.DeletedAt is null))
            {
                string? content;
                try
                {
                    content = row.Id == index.CurrentId ? note.Content : Content(row.Content, note);
                }
                catch (NoteOperationException)
                {
                    content = null;
                }
                result.Add(new HistoryEntry
                {
                    Kind = HistoryEntryKind.Revision, NotePath = note.Path, Id = row.Id, Number = row.Number, Current = row.Id == index.CurrentId,
                    Timestamp = row.CreatedAt, Date = HistoryText.ParseDate(row.CreatedAt), Content = content, Incomplete = content is null,
                });
            }
            return result;
        }
        catch (Exception error) when (error is HistoryException or IOException or UnauthorizedAccessException)
        {
            issue = error.Message;
            return [];
        }
    }

    private sealed record Row(string Id, int Number, string CreatedAt, string Content, string? DeletedAt);

    private sealed record Index(Dictionary<string, object?> Object, string CurrentId, List<Row> Rows);

    private static Index Parse(byte[] bytes, string noteId)
    {
        static HistoryException Invalid() => new("This note’s revision data is incomplete or unsupported. Its original files are preserved.");
        var value = HistoryFiles.ParseObject(bytes);
        if (value is null || HistoryText.Integer(value.GetValueOrDefault("schema")) != 1 || value.GetValueOrDefault("noteId") as string != noteId
            || value.GetValueOrDefault("currentId") is not string current
            || HistoryText.Integer(value.GetValueOrDefault("nextNumber")) is not { } next || next < 2
            || AppleJson.Objects(value.GetValueOrDefault("revisions")) is not { } rows)
        {
            throw Invalid();
        }
        var revisions = new List<Row>();
        foreach (var row in rows)
        {
            if (row.GetValueOrDefault("id") is not string id || id.Length == 0
                || HistoryText.Integer(row.GetValueOrDefault("number")) is not { } number || number <= 0 || number >= next
                || row.GetValueOrDefault("createdAt") is not string created || HistoryText.ParseDate(created) is null
                || row.GetValueOrDefault("content") is not string content
                || (row.TryGetValue("deletedAt", out var deleted) && (deleted is not string deletedAt || HistoryText.ParseDate(deletedAt) is null)))
            {
                throw Invalid();
            }
            revisions.Add(new Row(id, number, created, content, deleted as string));
        }
        if (revisions.Select(row => row.Id).Distinct(StringComparer.Ordinal).Count() != rows.Count
            || revisions.Select(row => row.Number).Distinct().Count() != rows.Count
            || !revisions.Any(row => row.Id == current && row.DeletedAt is null)
            || (value.TryGetValue("commitToken", out var token) && token is not string))
        {
            throw Invalid();
        }
        if (value.TryGetValue("ownedFiles", out var files)
            && (files is not List<object?> list || !list.All(item => item is string path && ValidPath(path))))
        {
            throw Invalid();
        }
        return new Index(value, current, revisions);
    }

    private static bool ValidPath(string path) =>
        path.Length > 0 && !path.StartsWith('/') && !path.Contains('\\', StringComparison.Ordinal) && !path.Contains('\0', StringComparison.Ordinal)
        && !path.Split('/').Any(part => part is "" or "." or "..") && !DrivePattern().IsMatch(path);

    /// <summary><c>NativeRevisions.content</c>: a frozen revision shown under
    /// today's title and header, with its own file metadata.</summary>
    internal static string Content(string frozen, AppleNote note)
    {
        var body = new AppleNote(note.Path, frozen).Body;
        if (TitlePattern().Match(note.Body) is { Success: true } title)
        {
            var line = AppleText.TrimWhitespaceAndNewlines(title.Value);
            body = TitlePattern().Match(body) is { Success: true } first
                ? body[..first.Index] + line + body[(first.Index + first.Length)..]
                : line + "\n\n" + body;
        }
        var content = note.ReplacingBody(body);
        var stored = new AppleFrontmatter(frozen);
        foreach (var key in FileKeys)
        {
            var entry = stored.Entry(key);
            if (entry is not null && entry.Value is null)
            {
                throw new NoteOperationException("A revision has unsupported file metadata. Its original data is preserved.");
            }
            content = new AppleFrontmatter(content).Setting(key, entry?.Value);
        }
        return content;
    }

    [GeneratedRegex(@"^\s*\S[^\r\n]*")]
    private static partial Regex TitlePattern();

    [GeneratedRegex("^[A-Za-z]:")]
    private static partial Regex DrivePattern();
}
