using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Zerus.Core.History;

namespace Zerus.Core.Links.Files;

public enum FileHubKind
{
    /// <summary>A file inside the vault (<c>zerus-file-path</c> is vault-relative).</summary>
    Vault,
    /// <summary>A file under a shared file location (mapped per device).</summary>
    Location,
    /// <summary>A file only this device can locate.</summary>
    Local,
}

/// <summary>How a linked document is stored (<c>NativeFileStorage</c>).</summary>
public enum FileStorage
{
    /// <summary>“Copy into vault”: a portable copy in <c>.zerus/attachments/</c>.</summary>
    Copy,
    /// <summary>“Keep original connection”.</summary>
    External,
    /// <summary>“Keep connection and backup”: the original plus a frozen vault copy.</summary>
    Backup,
}

/// <summary>
/// A file note's connection (<c>NativeFileHub</c>, native-ios/Sources/NativeFileHubs.swift):
/// the <c>zerus-file-id</c>, <c>-name</c>, <c>-kind</c>, <c>-location</c>,
/// <c>-path</c> and <c>-managed</c> keys.
/// </summary>
public sealed partial record FileHub(string Id, string Name, FileHubKind Kind, string? Path = null, string? LocationId = null, bool Managed = false)
{
    internal static readonly string[] Keys = ["zerus-file-id", "zerus-file-name", "zerus-file-kind", "zerus-file-location", "zerus-file-path", "zerus-file-managed"];

    public static string KindName(FileHubKind kind) => kind switch
    {
        FileHubKind.Vault => "vault",
        FileHubKind.Location => "location",
        _ => "local",
    };

    /// <summary>The connection a note's content describes, or null.</summary>
    public static FileHub? From(string content)
    {
        var fields = new AppleFrontmatter(content);
        string? Text(string key) =>
            fields.Entry(key)?.Value is { Kind: AppleValueKind.Text } value && AppleText.TrimWhitespaceAndNewlines(value.Text) is { Length: > 0 } trimmed ? trimmed : null;
        if (Text(Keys[0]) is not { } id || Text(Keys[1]) is not { } name || Text(Keys[2]) is not { } raw)
        {
            return null;
        }
        FileHubKind? kind = raw switch
        {
            "vault" => FileHubKind.Vault,
            "location" => FileHubKind.Location,
            "local" => FileHubKind.Local,
            _ => null,
        };
        if (kind is not { } known)
        {
            return null;
        }
        var path = Text(Keys[4]) is { } stored ? Relative(stored) : null;
        var location = Text(Keys[3]);
        if ((known != FileHubKind.Local && path is null) || (known == FileHubKind.Location && location is null))
        {
            return null;
        }
        var managed = fields.Entry(Keys[5])?.Value is { Kind: AppleValueKind.Checkbox, Text: "true" };
        return new FileHub(id, name, known, path, location, managed);
    }

    /// <summary><c>NativeFileHub.relative</c>: a safe relative path with
    /// forward slashes, or null (absolute, drive, empty, <c>.</c>/<c>..</c>
    /// segments, control characters).</summary>
    public static string? Relative(string value)
    {
        value = value.Replace('\\', '/');
        if (value.StartsWith("./", StringComparison.Ordinal))
        {
            value = value[2..];
        }
        if (value.Length == 0 || value.StartsWith('/') || DrivePattern().IsMatch(value)
            || value.Any(c => CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format)
            || value.Split('/').Any(part => part is "" or "." or ".."))
        {
            return null;
        }
        return value;
    }

    /// <summary><c>setting(in:)</c>: writes every key in order (removing
    /// <c>-location</c>/<c>-managed</c> when unset).</summary>
    public string Setting(string content)
    {
        AppleValue?[] values =
        [
            AppleValue.FromText(Id), AppleValue.FromText(Name), AppleValue.FromText(KindName(Kind)),
            LocationId is null ? null : AppleValue.FromText(LocationId),
            Path is null ? null : AppleValue.FromText(Path),
            Managed ? new AppleValue(AppleValueKind.Checkbox, "true", []) : null,
        ];
        var next = content;
        for (var index = 0; index < Keys.Length; index++)
        {
            next = new AppleFrontmatter(next).Setting(Keys[index], values[index]);
        }
        return next;
    }

    /// <summary><c>portableBody</c>: a vault file's body with a plain
    /// Markdown link to it appended (for copying and export).</summary>
    public string PortableBody(string body)
    {
        if (Kind != FileHubKind.Vault || Path is null)
        {
            return body;
        }
        var label = LabelUnsafe().Replace(Name, string.Empty);
        return body + "\n\n[" + label + "](" + NoteMoves.EncodedPath(Path, string.Empty) + ")\n";
    }

    /// <summary><c>NativeFileHub.detached</c>: the content without file keys.</summary>
    public static string Detached(string content) =>
        Keys.Aggregate(content, (text, key) => new AppleFrontmatter(text).Setting(key, null));

    [GeneratedRegex("^[A-Za-z]:/")]
    private static partial Regex DrivePattern();

    [GeneratedRegex(@"[\[\]\r\n]")]
    internal static partial Regex LabelUnsafe();
}

/// <summary>A stored vault attachment record (<c>NativeFileAttachment</c>)
/// from a note's <c>zerus-attachments</c> list.</summary>
public sealed record FileAttachment(string Id, string Name, string Path)
{
    public static List<FileAttachment> All(string content)
    {
        if (new AppleFrontmatter(content).Entry("zerus-attachments")?.Value is not { Kind: AppleValueKind.List } list)
        {
            return [];
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<FileAttachment>();
        foreach (var item in list.Items)
        {
            Dictionary<string, object?>? raw;
            try
            {
                raw = AppleJson.Parse(Encoding.UTF8.GetBytes(item)) as Dictionary<string, object?>;
            }
            catch (System.Text.Json.JsonException)
            {
                continue;
            }
            if (raw?.GetValueOrDefault("id") is string id && raw.GetValueOrDefault("name") is string name && raw.GetValueOrDefault("kind") as string == "vault"
                && raw.GetValueOrDefault("path") is string path && FileHub.Relative(path) is { } normalized && seen.Add(id))
            {
                result.Add(new FileAttachment(id, name, normalized));
            }
        }
        return result;
    }
}

/// <summary>A file note on disk.</summary>
public sealed record FileHubNote(string Path, string Content, FileHub Hub)
{
    public string Title => new AppleNote(Path, Content).Title;

    /// <summary><c>unfiledFileHub</c>: still in <c>.zerus/files/</c>.</summary>
    public bool Unfiled => Path.StartsWith(FileHubs.Folder + "/", StringComparison.Ordinal);

    public bool Trashed => Path.StartsWith(".trash/", StringComparison.Ordinal);
}

/// <summary>What <see cref="FileHubs.Prepare(string, FileHubRequest)"/> saves.</summary>
public sealed record FileHubRequest
{
    /// <summary>The existing note to change, or null to create a file note.</summary>
    public string? NotePath { get; init; }

    /// <summary>The existing note's text as last read (required with <see cref="NotePath"/>).</summary>
    public string? ExpectedContent { get; init; }

    /// <summary>The connection the note had when the action opened.</summary>
    public FileHub? Original { get; init; }

    /// <summary>The new connection (see <see cref="FileMappings.Reference"/>),
    /// or null to detach the document.</summary>
    public FileHub? Reference { get; init; }

    public string Title { get; init; } = string.Empty;

    /// <summary>The folder for a new file note ("" = vault root, <c>.zerus/files</c> = unfiled).</summary>
    public string Folder { get; init; } = FileHubs.Folder;

    /// <summary>The chosen file (required for <see cref="FileStorage.Copy"/> and <see cref="FileStorage.Backup"/>).</summary>
    public string? SourcePath { get; init; }

    public FileStorage Storage { get; init; } = FileStorage.Copy;

    /// <summary>The file locations read when the action opened (a dependency of location references).</summary>
    public FileLocations? Locations { get; init; }
}

/// <summary>A reviewed file-note change from <see cref="FileHubs.Prepare(string, FileHubRequest)"/>.</summary>
public sealed class FileHubPlan
{
    internal FileHubPlan(string path, string content, string? previous, List<FileChange> changes, SortedSet<string> inventory, string? sourcePath, byte[]? sourceBytes)
    {
        NotePath = path;
        Content = content;
        Previous = previous;
        Changes = changes;
        Inventory = inventory;
        SourcePath = sourcePath;
        SourceBytes = sourceBytes;
    }

    public string NotePath { get; }

    public string Content { get; }

    /// <summary>Vault files the change creates (the note and copied files).</summary>
    public IReadOnlyList<string> Created => Changes.Where(change => change.Before is null && change.After is not null).Select(change => change.Path).ToList();

    internal string? Previous { get; }
    internal List<FileChange> Changes { get; }
    internal SortedSet<string> Inventory { get; }
    internal string? SourcePath { get; }
    internal byte[]? SourceBytes { get; }
}

/// <summary>
/// The Files hub shared with the Apple apps (<c>VaultFiles.saveFileHub</c>,
/// <c>NativeFileLocations</c> and <c>changeFileLocation</c> in
/// native-ios/Sources/NativeFileHubs.swift; behaviour of
/// native-macos/Sources/MacFileHubs.swift): link a document to a new or
/// existing note by copying it into <c>.zerus/attachments/&lt;uuid&gt;/</c>,
/// keeping the original connection, or both (a frozen backup listed in
/// <c>zerus-attachments</c>); replace or detach it later. Device-local
/// access to original files is <see cref="FileMappings"/>.
/// </summary>
public static partial class FileHubs
{
    public const string Folder = ".zerus/files";
    public const long CopyLimit = 50 * 1024 * 1024;

    /// <summary>Every file note in the vault, Trash included.</summary>
    public static List<FileHubNote> All(string root) =>
        LinkFiles.Scan(root).Select(note => FileHub.From(note.Content) is { } hub ? new FileHubNote(note.Path, note.Content, hub) : null)
            .OfType<FileHubNote>().ToList();

    /// <summary><c>fileNoteName</c>: separators, colons and control
    /// characters become hyphens.</summary>
    public static string FileNoteName(string text)
    {
        var safe = UnsafeName().Replace(text, "-");
        return safe.Length == 0 || safe is "." or ".." ? "Document" : safe;
    }

    /// <summary>The note (outside Trash, other than <paramref name="excludingPath"/>)
    /// whose document resolves on this device to the same file as
    /// <paramref name="sourcePath"/>: the Mac never creates a second note for
    /// one physical file.</summary>
    public static FileHubNote? FindExisting(string root, FileMappings mappings, string sourcePath, string? excludingPath = null)
    {
        var target = FileMappings.CanonicalPath(sourcePath);
        foreach (var note in All(root))
        {
            if (note.Trashed || note.Path == excludingPath)
            {
                continue;
            }
            try
            {
                if (string.Equals(FileMappings.CanonicalPath(mappings.Resolve(note.Hub)), target, StringComparison.OrdinalIgnoreCase))
                {
                    return note;
                }
            }
            catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
            {
            }
        }
        return null;
    }

    /// <summary>Reads a chosen document for copying (at most 50 MB).</summary>
    public static byte[] ReadForCopy(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new NoteOperationException(Directory.Exists(path) ? "Choose an available document rather than a folder or package." : "The selected file is unavailable.");
        }
        if (info.Length > CopyLimit)
        {
            throw new NoteOperationException("Choose a file smaller than 50 MB to copy.");
        }
        var bytes = File.ReadAllBytes(path);
        return bytes.Length > CopyLimit ? throw new NoteOperationException("Choose a file smaller than 50 MB to copy.") : bytes;
    }

    /// <summary>
    /// <c>saveFileHub</c>: computes the note text and every file a link,
    /// replacement or detach writes, without writing anything. The vault
    /// copy or backup is read from <see cref="FileHubRequest.SourcePath"/> now
    /// and checked again by <see cref="Apply"/>.
    /// </summary>
    public static FileHubPlan Prepare(string root, FileHubRequest request) => Prepare(root, request, LinkFiles.NewId);

    internal static FileHubPlan Prepare(string root, FileHubRequest request, Func<string> newId)
    {
        ArgumentNullException.ThrowIfNull(request);
        var basis = LinkFiles.Scan(root);
        var inventory = LinkFiles.Inventory(root);
        AppleNote? note = null;
        if (request.NotePath is { } existingPath)
        {
            note = new AppleNote(existingPath, request.ExpectedContent ?? throw new ArgumentException("ExpectedContent is required with NotePath.", nameof(request)));
            if (note.Trashed || basis.Find(item => item.Path == note.Path)?.Content != note.Content || FileHub.From(note.Content) != request.Original)
            {
                throw new NoteOperationException("The linked file or note changed. Reopen the file action.");
            }
        }
        var id = note?.StableId ?? newId();
        var clean = LineBreaks().Replace(AppleText.TrimWhitespaceAndNewlines(request.Title), " ");
        var title = clean.Length == 0 ? "Document" : clean;
        var path = note?.Path;
        if (path is null)
        {
            if (request.Folder.Length > 0 && (FileHub.Relative(request.Folder) != request.Folder || request.Folder.EndsWith('/')))
            {
                throw new NoteOperationException("Choose a valid folder for this document note.");
            }
            path = (request.Folder.Length == 0 ? string.Empty : request.Folder + "/") + FileNoteName(title) + ".md";
            var stem = path[..^3];
            for (var count = 2; basis.Any(item => item.Path == path) || VaultTransaction.Exists(VaultTransaction.Full(root, path)); count++)
            {
                path = stem + " " + count.ToString(CultureInfo.InvariantCulture) + ".md";
            }
        }
        var content = note?.Content ?? "---\nzerus-id: " + id + "\n---\n# " + title + "\n\n";
        var assets = new List<FileChange>();
        byte[]? sourceBytes = null;
        if (request.Reference is { } reference)
        {
            if (request.Storage is FileStorage.Copy or FileStorage.Backup)
            {
                if (request.SourcePath is not { } source)
                {
                    throw new NoteOperationException("Choose the file again.");
                }
                sourceBytes = ReadForCopy(source);
                var owned = ".zerus/attachments/" + newId() + "/" + FileNoteName(reference.Name);
                assets.Add(new FileChange(owned, null, sourceBytes));
                if (request.Storage == FileStorage.Copy)
                {
                    reference = new FileHub(reference.Id, reference.Name, FileHubKind.Vault, owned, null, Managed: true);
                }
                else
                {
                    content = WithBackup(path, content, reference.Name, owned, newId());
                }
            }
            content = reference.Setting(content);
        }
        else
        {
            content = FileHub.Detached(content);
        }
        var changes = LinkFiles.Reads(basis, item => item.Path == path ? content : null);
        if (note is null)
        {
            changes.Add(new FileChange(path, null, LinkFiles.Bytes(content)));
        }
        changes.AddRange(assets);
        if (request.Reference?.Kind == FileHubKind.Location)
        {
            var locations = request.Locations?.Bytes;
            changes.Add(new FileChange(FileLocations.RelativePath, locations, locations));
        }
        return new FileHubPlan(path, content, note?.Content, changes, inventory, sourceBytes is null ? null : request.SourcePath, sourceBytes);
    }

    /// <summary>Writes a prepared plan in one vault transaction. Refuses
    /// (writing nothing) when notes were added or removed, a note or the file
    /// locations changed, or the chosen original changed since
    /// <see cref="Prepare(string, FileHubRequest)"/>. Records version history
    /// for an existing note.</summary>
    public static void Apply(string root, FileHubPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var prepared = SavedLinks.IncludingIndex(root, plan.Changes);
        VaultTransaction.Apply(root, prepared, () =>
        {
            if (!LinkFiles.Inventory(root).SetEquals(plan.Inventory))
            {
                throw new NoteOperationException("Notes changed. Reopen this file action before saving.");
            }
            if (plan.SourcePath is { } source && (!File.Exists(source) || !VaultTransaction.Same(File.ReadAllBytes(source), plan.SourceBytes)))
            {
                throw new NoteOperationException("The original file changed while saving. Choose it again to review the current file.");
            }
        });
        if (plan.Previous is { } previous && previous != plan.Content)
        {
            NoteHistory.RecordSave(root, plan.NotePath, previous, plan.Content);
        }
    }

    /// <summary>Lists the backup in <c>zerus-attachments</c> and appends a
    /// <c>Backup: [name](zerus-attachment:id)</c> line to the body.</summary>
    private static string WithBackup(string path, string content, string name, string owned, string backupId)
    {
        var fields = new AppleFrontmatter(content);
        List<string> existing = [];
        if (fields.Entry("zerus-attachments") is { } entry)
        {
            if (entry.Value is not { Kind: AppleValueKind.List } list)
            {
                throw new NoteOperationException("This note's attachment metadata uses an unsupported format. Its original bytes are preserved.");
            }
            existing = list.Items.ToList();
        }
        string record;
        try
        {
            record = AppleJson.Write(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = backupId, ["name"] = name, ["kind"] = "vault", ["path"] = owned, ["managed"] = true,
            }, pretty: false);
        }
        catch (AppleJsonUnsupportedException)
        {
            throw new NoteOperationException("This document’s name can’t be stored exactly like the Mac. Rename the file and try again.");
        }
        content = fields.Setting("zerus-attachments", AppleValue.FromList([.. existing, record]));
        var temporary = new AppleNote(path, content);
        var newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        return temporary.ReplacingBody(temporary.Body + newline + "Backup: [" + FileHub.LabelUnsafe().Replace(name, string.Empty) + "](zerus-attachment:" + backupId + ")" + newline);
    }

    /// <summary>
    /// <c>promoteLocalFileHubs</c>: rewrites device-only (<c>local</c>)
    /// connections as vault or location references once this device's
    /// located file sits inside the vault or a mapped location, then forgets
    /// the device-only mapping. Best effort: a note that fails keeps its
    /// connection. Returns the promoted note paths.
    /// </summary>
    public static List<string> PromoteLocal(string root, FileMappings mappings)
    {
        ArgumentNullException.ThrowIfNull(mappings);
        var promoted = new List<string>();
        FileLocations locations;
        try
        {
            locations = FileLocations.Read(root);
        }
        catch (NoteOperationException)
        {
            return promoted;
        }
        foreach (var note in All(root).Where(note => !note.Trashed && note.Hub.Kind == FileHubKind.Local))
        {
            try
            {
                if (mappings.Promotion(note.Hub, locations.Locations) is not { } reference)
                {
                    continue;
                }
                var plan = Prepare(root, new FileHubRequest
                {
                    NotePath = note.Path, ExpectedContent = note.Content, Original = note.Hub, Reference = reference,
                    Storage = FileStorage.External, Locations = locations,
                });
                Apply(root, plan);
                mappings.Locate(note.Hub.Id, null);
                promoted.Add(note.Path);
            }
            catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
            {
            }
        }
        return promoted;
    }

    [GeneratedRegex(@"[/\\:\x00-\x1F]")]
    private static partial Regex UnsafeName();

    [GeneratedRegex(@"[\r\n]+")]
    private static partial Regex LineBreaks();
}
