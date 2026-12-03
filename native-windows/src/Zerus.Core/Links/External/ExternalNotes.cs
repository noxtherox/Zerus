using System.Globalization;
using System.Text;
using System.Text.Json;
using Zerus.Core.Links.Files;

namespace Zerus.Core.Links.External;

/// <summary>A Markdown file outside the vault that this device edits in
/// place (<c>NativeExternalEntry</c>).</summary>
public sealed record ExternalEntry(Guid Id, string Name, string Path, DateTimeOffset Opened)
{
    /// <summary>The containing folder's name.</summary>
    public string Parent => System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(Path)) is { Length: > 0 } name ? name : "Files";
}

/// <summary>An external file as read (<c>NativeExternalSnapshot</c>): its
/// exact bytes, compared again before every save.</summary>
public sealed class ExternalSnapshot
{
    internal ExternalSnapshot(ExternalEntry entry, byte[] bytes, DateTimeOffset modified)
    {
        Entry = entry;
        Bytes = bytes;
        Modified = modified;
    }

    public ExternalEntry Entry { get; }

    /// <summary>The canonical file path.</summary>
    public string Path => Entry.Path;

    public byte[] Bytes { get; }

    public DateTimeOffset Modified { get; }

    public bool HasBom => Bytes.Length >= 3 && Bytes[0] == 0xEF && Bytes[1] == 0xBB && Bytes[2] == 0xBF;

    /// <summary>The text without its byte-order mark.</summary>
    public string Content => Encoding.UTF8.GetString(Bytes, HasBom ? 3 : 0, Bytes.Length - (HasBom ? 3 : 0));

    /// <summary>The bytes <paramref name="text"/> saves as (keeping a BOM).</summary>
    public byte[] Encoded(string text)
    {
        var body = NoteEdit.Utf8.GetBytes(text);
        return HasBom ? [0xEF, 0xBB, 0xBF, .. body] : body;
    }
}

/// <summary>A device-private recovery draft (<c>NativeExternalDraft</c>).
/// <see cref="Updated"/> is seconds since 2001-01-01 (Swift <c>Date</c>).</summary>
public sealed record ExternalDraft(int Version, Guid NoteId, string Name, byte[] Baseline, string Content, double Updated)
{
    public static ExternalDraft Create(Guid noteId, string name, byte[] baseline, string content) =>
        new(1, noteId, name, baseline, content, (DateTimeOffset.UtcNow - ExternalNotes.ReferenceDate).TotalSeconds);

    public bool HasUnsavedChanges
    {
        get
        {
            var bom = Baseline.Length >= 3 && Baseline[0] == 0xEF && Baseline[1] == 0xBB && Baseline[2] == 0xBF;
            return LinkFiles.Decode(bom ? Baseline[3..] : Baseline) != Content;
        }
    }

    internal bool Same(ExternalDraft? other) =>
        other is not null && other.Updated.Equals(Updated) && other.Content == Content && other.Baseline.AsSpan().SequenceEqual(Baseline);
}

/// <summary>
/// Markdown files outside the vault, edited in place
/// (<c>NativeExternalNotesStorage</c>, native-ios/Sources/NativeExternalNotes.swift;
/// behaviour of native-macos/Sources/MacExternalNotes.swift). The list of
/// files, recovery drafts and project folders are private to this device and
/// live under <see cref="Directory"/> (<c>files.json</c>, <c>Drafts/</c>);
/// source files never receive Zerus ids or metadata. Every save compares the
/// file with the bytes it was read as, so an edit made elsewhere is never
/// overwritten. Files are UTF-8 Markdown (<c>.md</c>/<c>.markdown</c>) up to 10 MB.
/// <para>Windows has no security-scoped bookmarks: entries store the file
/// path, and a file replaced by another editor with identical bytes is not
/// distinguished from the original.</para>
/// </summary>
public sealed class ExternalNotes(string directory)
{
    public const int Limit = 10 * 1024 * 1024;
    internal static readonly DateTimeOffset ReferenceDate = new(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private const string Unreadable = "The saved external-note list is unreadable or uses a newer format. Its original data and your files are preserved.";

    public string Directory { get; } = directory;

    private string Registry => System.IO.Path.Combine(Directory, "files.json");

    private string DraftPath(Guid id) => System.IO.Path.Combine(Directory, "Drafts", Upper(id) + ".json");

    internal static string Upper(Guid id) => id.ToString("D").ToUpperInvariant();

    // ---- Registry ----

    private sealed class Rows(Dictionary<string, object?> value, List<Dictionary<string, object?>> rows)
    {
        public Dictionary<string, object?> Value { get; } = value;
        public List<Dictionary<string, object?>> List { get; } = rows;

        public List<ExternalEntry> Entries => List.Select(Entry).OrderByDescending(entry => entry.Opened).ToList();

        public static ExternalEntry Entry(Dictionary<string, object?> row) => new(
            Guid.Parse((string)row["id"]!), (string)row["name"]!, (string)row["path"]!,
            DateTimeOffset.UnixEpoch.AddSeconds(double.Parse(((AppleJsonNumber)row["opened"]!).Raw, CultureInfo.InvariantCulture)));

        public byte[] Bytes()
        {
            Value["entries"] = List.Cast<object?>().ToList();
            return Encoding.UTF8.GetBytes(AppleJson.Write(Value, pretty: true, emptyContainers: true, fractions: true));
        }
    }

    private Rows ReadRegistry()
    {
        var info = new FileInfo(Registry);
        if (!info.Exists)
        {
            return new Rows(new Dictionary<string, object?>(StringComparer.Ordinal) { ["version"] = new AppleJsonNumber("1") }, []);
        }
        if (info.LinkTarget is not null)
        {
            throw new NoteOperationException(Unreadable);
        }
        try
        {
            if (AppleJson.Parse(File.ReadAllBytes(Registry)) is not Dictionary<string, object?> value || History.HistoryText.Integer(value.GetValueOrDefault("version")) != 1
                || AppleJson.Objects(value.GetValueOrDefault("entries")) is not { } rows)
            {
                throw new NoteOperationException(Unreadable);
            }
            var ids = new HashSet<Guid>();
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                if (row.GetValueOrDefault("id") is not string text || !Guid.TryParse(text, out var id) || !ids.Add(id)
                    || row.GetValueOrDefault("name") is not string || row.GetValueOrDefault("path") is not string path || !paths.Add(path)
                    || row.GetValueOrDefault("opened") is not AppleJsonNumber opened
                    || !double.TryParse(opened.Raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) || !double.IsFinite(seconds))
                {
                    throw new NoteOperationException(Unreadable);
                }
            }
            return new Rows(value, rows);
        }
        catch (JsonException)
        {
            throw new NoteOperationException(Unreadable);
        }
    }

    private T Mutate<T>(Func<Rows, T> work)
    {
        using var held = DeviceLock.Acquire(Directory);
        var rows = ReadRegistry();
        var answer = work(rows);
        VaultTransaction.WriteAtomic(Registry, rows.Bytes());
        return answer;
    }

    /// <summary>The tracked files, most recently opened first.</summary>
    public IReadOnlyList<ExternalEntry> Entries()
    {
        using var held = DeviceLock.Acquire(Directory);
        return ReadRegistry().Entries;
    }

    // ---- Files ----

    /// <summary><c>NativeExternalAccess</c>: a Markdown file that is not a link.</summary>
    internal static string Access(string path)
    {
        if (System.IO.Path.GetExtension(path).ToLowerInvariant() is not (".md" or ".markdown"))
        {
            throw new NoteOperationException("Choose a Markdown file (.md or .markdown) to edit in place.");
        }
        var info = new FileInfo(path);
        if (info.Exists && info.LinkTarget is not null)
        {
            throw new NoteOperationException("Choose the original Markdown file rather than a symbolic link.");
        }
        return FileMappings.CanonicalPath(path);
    }

    internal static (byte[] Bytes, DateTimeOffset Modified) ReadFile(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new NoteOperationException("This Markdown file is unavailable. Locate it again.");
        }
        if (info.LinkTarget is not null)
        {
            throw new NoteOperationException("The selected file moved or became a link. Open it again; your draft is kept.");
        }
        if (info.Length > Limit)
        {
            throw new NoteOperationException("Choose a Markdown file smaller than 10 MB for native editing.");
        }
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length > Limit || bytes.AsSpan().IndexOf((byte)0) >= 0 || LinkFiles.Decode(bytes) is null)
        {
            throw new NoteOperationException("This file is too large or is not UTF-8 Markdown. The original is unchanged.");
        }
        return (bytes, new DateTimeOffset(info.LastWriteTimeUtc));
    }

    private static Dictionary<string, object?> Touch(Dictionary<string, object?> row, string selected, string canonical)
    {
        row["name"] = System.IO.Path.GetFileName(selected);
        row["path"] = canonical;
        row["location"] = new Uri(canonical).AbsoluteUri;
        row["opened"] = new AppleJsonNumber(RecordJson.Number((DateTimeOffset.UtcNow - DateTimeOffset.UnixEpoch).TotalSeconds));
        return row;
    }

    /// <summary><c>open(selected:)</c>: reads a chosen file and tracks it
    /// (reusing its entry when it is already tracked).</summary>
    public ExternalSnapshot Open(string path)
    {
        var canonical = Access(path);
        var (bytes, modified) = ReadFile(canonical);
        var entry = Mutate(rows =>
        {
            var matches = rows.List.Where(row => string.Equals((string)row["path"]!, canonical, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count > 1)
            {
                throw new NoteOperationException("Multiple saved entries refer to this file. Their original records are preserved.");
            }
            var row = matches.FirstOrDefault();
            if (row is null)
            {
                row = new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = Upper(Guid.NewGuid()) };
                rows.List.Add(row);
            }
            return Rows.Entry(Touch(row, path, canonical));
        });
        return new ExternalSnapshot(entry, bytes, modified);
    }

    /// <summary><c>reopen</c>: reads a tracked file again.</summary>
    public ExternalSnapshot Reopen(Guid id)
    {
        var original = Entries().FirstOrDefault(entry => entry.Id == id) ?? throw new NoteOperationException("This file is no longer tracked. Open it again.");
        return Relocate(id, original.Path, "Another saved entry already refers to this file. Original records are preserved.");
    }

    /// <summary><c>locate</c>: points a tracked entry at a newly chosen file
    /// (after the original moved).</summary>
    public ExternalSnapshot Locate(Guid id, string path) => Relocate(id, path, "This selected file is already tracked by another entry.");

    private ExternalSnapshot Relocate(Guid id, string path, string duplicate)
    {
        var canonical = Access(path);
        var (bytes, modified) = ReadFile(canonical);
        var entry = Mutate(rows =>
        {
            var row = rows.List.Find(row => (string)row["id"]! == Upper(id) || Guid.Parse((string)row["id"]!) == id)
                ?? throw new NoteOperationException("This file is no longer tracked. Open it again.");
            if (rows.List.Any(other => other != row && string.Equals((string)other["path"]!, canonical, StringComparison.OrdinalIgnoreCase)))
            {
                throw new NoteOperationException(duplicate);
            }
            return Rows.Entry(Touch(row, path, canonical));
        });
        return new ExternalSnapshot(entry, bytes, modified);
    }

    private void ValidateRegistration(ExternalSnapshot snapshot)
    {
        if (!Entries().Any(entry => entry.Id == snapshot.Entry.Id && string.Equals(entry.Path, snapshot.Path, StringComparison.OrdinalIgnoreCase)))
        {
            throw new NoteOperationException("This file is no longer tracked at its original location. Reopen it; your draft is kept.");
        }
    }

    /// <summary><c>refresh</c>: the file's current bytes.</summary>
    public ExternalSnapshot Refresh(ExternalSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ValidateRegistration(snapshot);
        var (bytes, modified) = ReadFile(snapshot.Path);
        return new ExternalSnapshot(snapshot.Entry, bytes, modified);
    }

    /// <summary><c>save</c>: writes <paramref name="content"/> (keeping the
    /// BOM) only when the file still has the snapshot's bytes.</summary>
    public ExternalSnapshot Save(ExternalSnapshot snapshot, string content)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var replacement = snapshot.Encoded(content);
        if (replacement.Length > Limit)
        {
            throw new NoteOperationException("The draft exceeds the 10 MB editing limit. Share it before making further changes.");
        }
        using var held = DeviceLock.Acquire(Directory);
        if (!ReadRegistry().Entries.Any(entry => entry.Id == snapshot.Entry.Id && string.Equals(entry.Path, snapshot.Path, StringComparison.OrdinalIgnoreCase)))
        {
            throw new NoteOperationException("Saved access changed. Your draft is kept; reopen the file.");
        }
        if (!string.Equals(Access(snapshot.Path), snapshot.Path, StringComparison.OrdinalIgnoreCase))
        {
            throw new NoteOperationException("The selected file moved or became a link. Open it again; your draft is kept.");
        }
        byte[] current;
        try
        {
            current = ReadFile(snapshot.Path).Bytes;
        }
        catch (NoteOperationException)
        {
            throw new NoteOperationException("This file changed in another editor. Your draft is kept on this device. Share the draft before reloading the current file.");
        }
        if (!current.AsSpan().SequenceEqual(snapshot.Bytes))
        {
            throw new NoteOperationException("This file changed in another editor. Your draft is kept on this device. Share the draft before reloading the current file.");
        }
        VaultTransaction.WriteAtomic(snapshot.Path, replacement);
        return new ExternalSnapshot(snapshot.Entry, replacement, DateTimeOffset.UtcNow);
    }

    // ---- Drafts ----

    /// <summary>The recovery draft kept for a file, if any.</summary>
    public ExternalDraft? Draft(Guid id)
    {
        var path = DraftPath(id);
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            return null;
        }
        var unreadable = new NoteOperationException("This file has an unreadable recovery draft. Its original draft is preserved; share the file before editing it elsewhere.");
        if (info.LinkTarget is not null)
        {
            throw unreadable;
        }
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            var value = document.RootElement;
            var draft = new ExternalDraft(value.GetProperty("version").GetInt32(), Guid.Parse(value.GetProperty("noteID").GetString()!),
                value.GetProperty("name").GetString()!, value.GetProperty("baseline").GetBytesFromBase64(), value.GetProperty("content").GetString()!,
                value.GetProperty("updated").GetDouble());
            if (draft.Version != 1 || draft.NoteId != id || draft.Baseline.Length > Limit || NoteEdit.Utf8.GetByteCount(draft.Content) > Limit)
            {
                throw unreadable;
            }
            return draft;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentNullException)
        {
            throw unreadable;
        }
    }

    /// <summary><c>keepDraft</c>: replaces the recovery draft, refusing when
    /// another window changed it since <paramref name="replacing"/>.</summary>
    public void KeepDraft(ExternalDraft draft, ExternalDraft? replacing)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (draft.Version != 1 || draft.Baseline.Length > Limit || NoteEdit.Utf8.GetByteCount(draft.Content) > Limit
            || LinkFiles.Decode(draft.Baseline) is null || draft.Content.Contains('\0', StringComparison.Ordinal))
        {
            throw new NoteOperationException("This draft exceeds the supported UTF-8 Markdown limits. The previous recovery draft is preserved.");
        }
        using var held = DeviceLock.Acquire(Directory);
        if (!ReadRegistry().Entries.Any(entry => entry.Id == draft.NoteId))
        {
            throw new NoteOperationException("This file is no longer tracked. Your current text remains open; share it before closing.");
        }
        var current = Draft(draft.NoteId);
        if (current is null ? replacing is not null : !current.Same(replacing))
        {
            throw new NoteOperationException("Another window updated this recovery draft. Your current text remains open; share it before reloading.");
        }
        var path = DraftPath(draft.NoteId);
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        VaultTransaction.WriteAtomic(path, DraftBytes(draft));
    }

    /// <summary>Swift <c>JSONEncoder</c> field order.</summary>
    private static byte[] DraftBytes(ExternalDraft draft)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", draft.Version);
            writer.WriteString("noteID", Upper(draft.NoteId));
            writer.WriteString("name", draft.Name);
            writer.WriteBase64String("baseline", draft.Baseline);
            writer.WriteString("content", draft.Content);
            writer.WriteNumber("updated", draft.Updated);
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    /// <summary><c>forget</c>: stops tracking a file and deletes its draft;
    /// refuses while the draft has unsaved changes.</summary>
    public void Forget(Guid id)
    {
        using var held = DeviceLock.Acquire(Directory);
        var rows = ReadRegistry();
        if (Draft(id) is { HasUnsavedChanges: true })
        {
            throw new NoteOperationException("Save, share or discard this file’s recovery draft before removing its saved access.");
        }
        rows.List.RemoveAll(row => Guid.Parse((string)row["id"]!) == id);
        VaultTransaction.WriteAtomic(Registry, rows.Bytes());
        var draft = DraftPath(id);
        if (File.Exists(draft))
        {
            File.Delete(draft);
        }
    }

    // ---- Project folders ----

    /// <summary>The project folder chosen for a file (its images and linked files), if any.</summary>
    public ExternalProject? Project(ExternalSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ValidateRegistration(snapshot);
        using var held = DeviceLock.Acquire(Directory);
        var row = ReadRegistry().List.Find(row => Guid.Parse((string)row["id"]!) == snapshot.Entry.Id);
        return row?.GetValueOrDefault("projectPath") switch
        {
            null => null,
            string folder => new ExternalProject(folder, snapshot.Path),
            _ => throw new NoteOperationException("Saved project access is unreadable. Its original record is preserved."),
        };
    }

    /// <summary><c>mapProject</c>: remembers the folder containing the file
    /// and its attachments.</summary>
    public ExternalProject MapProject(ExternalSnapshot snapshot, string folder)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var project = new ExternalProject(folder, snapshot.Path);
        Mutate(rows =>
        {
            var row = rows.List.Find(row => Guid.Parse((string)row["id"]!) == snapshot.Entry.Id && string.Equals((string)row["path"]!, snapshot.Path, StringComparison.OrdinalIgnoreCase))
                ?? throw new NoteOperationException("This file moved or its saved access changed. Reopen it before choosing a project folder.");
            row["projectPath"] = project.Root;
            return true;
        });
        return project;
    }
}

/// <summary>
/// The folder an external file's local images and linked files live in
/// (<c>NativeExternalProjectFiles</c>): references resolve against the
/// file's folder and must stay inside the project folder.
/// </summary>
public sealed class ExternalProject
{
    public ExternalProject(string root, string source)
    {
        if (!System.IO.Directory.Exists(root))
        {
            throw new NoteOperationException("Choose a project folder containing this Markdown file and its attachments.");
        }
        Root = FileMappings.CanonicalPath(root);
        Source = source;
        Confine(source);
    }

    public string Root { get; }

    public string Source { get; }

    private string Confine(string path)
    {
        var canonical = FileMappings.CanonicalPath(path);
        if (!canonical.StartsWith(Root + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new NoteOperationException("This file is outside the project folder.");
        }
        return canonical;
    }

    /// <summary><c>location</c>: the file a relative (or <c>file:</c>)
    /// reference names, confined to the project folder.</summary>
    public string Location(string reference)
    {
        if (ExternalTransfer.LocalPath(reference) is not { } path)
        {
            throw new NoteOperationException("This attachment is not a local project file.");
        }
        if (path.Contains('\\', StringComparison.Ordinal))
        {
            throw new NoteOperationException("This attachment path is unsupported.");
        }
        var full = path.Length > 2 && path[1] == ':' ? path : System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Source)!, path.Replace('/', System.IO.Path.DirectorySeparatorChar));
        return Confine(System.IO.Path.GetFullPath(full));
    }

    /// <summary><c>importFragment</c> for one new file: copies an image or
    /// attachment to <c>assets/&lt;uuid&gt;-&lt;name&gt;</c> inside the project
    /// folder (never overwriting, never through a link out of the project) and
    /// returns its encoded reference relative to the Markdown file.</summary>
    public string ImportAsset(string name, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length > FileHubs.CopyLimit)
        {
            throw new NoteOperationException("Project attachments must be below 50 MB.");
        }
        if (!System.IO.Directory.Exists(Root) || !string.Equals(FileMappings.CanonicalPath(Root), Root, StringComparison.OrdinalIgnoreCase))
        {
            throw new NoteOperationException("The project folder moved or is unavailable. Choose it again.");
        }
        var safe = System.Text.RegularExpressions.Regex.Replace(name ?? string.Empty, @"[/\\:*?""<>|\x00-\x1F]", "-").Trim();
        if (safe.Length > 180) safe = safe[..180];
        if (safe.Length == 0 || safe.Trim('.').Length == 0) safe = "Attachment";
        var target = System.IO.Path.Combine(Root, "assets", Guid.NewGuid().ToString("D").ToLowerInvariant() + "-" + safe);
        Confine(target);
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
        Confine(target);
        using (var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
        }
        var relative = System.IO.Path.GetRelativePath(System.IO.Path.GetDirectoryName(Source)!, target).Replace(System.IO.Path.DirectorySeparatorChar, '/');
        return NoteOperations.EncodedPath(relative.StartsWith("../", StringComparison.Ordinal) ? relative : "./" + relative);
    }

    /// <summary>Reads a project file (at most 50 MB).</summary>
    public byte[] Read(string reference)
    {
        var path = Location(reference);
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > FileHubs.CopyLimit)
        {
            throw new NoteOperationException("Project attachments must be available files below 50 MB.");
        }
        var bytes = File.ReadAllBytes(path);
        return bytes.Length > FileHubs.CopyLimit ? throw new NoteOperationException("This attachment exceeds the 50 MB limit.") : bytes;
    }
}

/// <summary>Serializes device-private writes across windows and processes
/// (the Apple apps use <c>NSFileCoordinator</c>).</summary>
internal sealed class DeviceLock : IDisposable
{
    private readonly FileStream _stream;

    private DeviceLock(FileStream stream) => _stream = stream;

    public static DeviceLock Acquire(string directory)
    {
        System.IO.Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, ".lock");
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            try
            {
                return new DeviceLock(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(25);
            }
        }
    }

    public void Dispose() => _stream.Dispose();
}
