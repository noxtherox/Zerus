using System.Text;
using System.Text.RegularExpressions;

namespace Zerus.Core.Links;

/// <summary>A saved link: a note carrying <c>zerus-link-id</c> and
/// <c>zerus-link-url</c> (<c>NativeSavedLink</c>).</summary>
public sealed record SavedLink(string Id, string Address)
{
    /// <summary>The address in its canonical form, or null when it is not a
    /// valid (or not a checkable) web address.</summary>
    public string? Canonical => WebAddress.TryCanonical(Address);

    /// <summary>The host without a leading <c>www.</c>, else the address.</summary>
    public string DisplayName
    {
        get
        {
            string? host;
            try
            {
                host = WebAddress.Host(Address);
            }
            catch (NoteOperationException)
            {
                host = null;
            }
            return host is null ? Address : host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
        }
    }

    /// <summary>The saved link a note's content describes, or null.</summary>
    public static SavedLink? From(string content)
    {
        var fields = new AppleFrontmatter(content);
        if (fields.Entry("zerus-link-id")?.Value is not { Kind: AppleValueKind.Text } id
            || fields.Entry("zerus-link-url")?.Value is not { Kind: AppleValueKind.Text } address
            || AppleText.TrimWhitespaceAndNewlines(id.Text).Length == 0)
        {
            return null;
        }
        return new SavedLink(id.Text, address.Text);
    }
}

/// <summary>A saved-link note on disk.</summary>
public sealed record SavedLinkNote(string Path, string Content, SavedLink Link)
{
    public string Title => new AppleNote(Path, Content).Title;

    /// <summary><c>unfiledSavedLink</c>: still in <c>.zerus/links/</c>.</summary>
    public bool Unfiled => Path.StartsWith(SavedLinks.Folder + "/", StringComparison.Ordinal);

    public bool Trashed => Path.StartsWith(".trash/", StringComparison.Ordinal);
}

/// <summary>
/// Saved links shared with the Apple apps (native-ios/Sources/NativeSavedLinks.swift):
/// notes in <c>.zerus/links/&lt;uuid&gt;.md</c> (or filed anywhere in the
/// vault) with <c>zerus-link-id</c>/<c>zerus-link-url</c>, a managed
/// <c>&lt;url&gt;</c> card after the title, and the shared index
/// <c>.zerus/links.json</c> (a pretty-printed JSON array of the unfiled
/// link paths), kept in the same transaction as every link write or move.
/// Addresses use the Mac's browser identity (<see cref="WebAddress"/>).
/// </summary>
public static partial class SavedLinks
{
    public const string IndexPath = ".zerus/links.json";
    public const string Folder = ".zerus/links";
    private const string InvalidAddress = "Enter a valid http or https web address.";

    /// <summary><c>NativeSavedLink.sameAddress</c> (Mac): equal canonical forms.</summary>
    public static bool SameAddress(string left, string right)
    {
        var a = WebAddress.TryCanonical(left);
        var b = WebAddress.TryCanonical(right);
        return a is not null && a == b;
    }

    /// <summary>Every saved link in the vault, Trash included.</summary>
    public static List<SavedLinkNote> All(string root) =>
        LinkFiles.Scan(root).Select(note => SavedLink.From(note.Content) is { } link ? new SavedLinkNote(note.Path, note.Content, link) : null)
            .OfType<SavedLinkNote>().ToList();

    /// <summary>The paths in <c>.zerus/links.json</c> (foreign entries included).</summary>
    public static IReadOnlyList<string> ReadIndex(string root) => ParseIndex(LinkFiles.Read(root, IndexPath));

    /// <summary>
    /// <c>createSavedLink</c>: returns the existing note when an equivalent
    /// address is already saved (outside Trash); otherwise writes
    /// <c>.zerus/links/&lt;uuid&gt;.md</c> and adds it to the index.
    /// </summary>
    public static SavedLinkNote Create(string root, string address, string title) => Create(root, address, title, LinkFiles.NewId);

    internal static SavedLinkNote Create(string root, string address, string title, Func<string> newId)
    {
        var canonical = WebAddress.Canonical(address) ?? throw new NoteOperationException(InvalidAddress);
        var host = WebAddress.Host(address) ?? "Link";
        var notes = LinkFiles.Scan(root);
        var inventory = LinkFiles.Inventory(root);
        foreach (var note in notes)
        {
            if (!note.Trashed && SavedLink.From(note.Content) is { } existing && SameAddress(existing.Address, canonical))
            {
                return new SavedLinkNote(note.Path, note.Content, existing);
            }
        }
        var id = newId();
        var path = Folder + "/" + id + ".md";
        var fallback = host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
        var name = LineBreaks().Replace(AppleText.TrimWhitespaceAndNewlines(title), " ");
        var content = "# " + (name.Length == 0 ? fallback : name) + "\n\n<" + canonical + ">\n";
        foreach (var (key, value) in new[] { ("zerus-id", id), ("zerus-link-id", id), ("zerus-link-url", canonical) })
        {
            content = new AppleFrontmatter(content).Setting(key, AppleValue.FromText(value));
        }
        var changes = LinkFiles.Reads(notes);
        changes.Add(new FileChange(path, null, LinkFiles.Bytes(content)));
        LinkFiles.Apply(root, changes, inventory, "Links or notes changed. Try saving the address again.");
        return new SavedLinkNote(path, content, SavedLink.From(content)!);
    }

    /// <summary>
    /// <c>updateSavedLink</c>: changes the address of the saved link at
    /// <paramref name="path"/>, whose current text must still be
    /// <paramref name="expectedContent"/>. The managed card is moved to the
    /// new address; prose, definitions and code keep their bytes. Refuses an
    /// address another link already saves. Returns the new content (or the
    /// unchanged content when the address is equivalent).
    /// </summary>
    public static string UpdateAddress(string root, string path, string expectedContent, string address)
    {
        var note = new AppleNote(path, expectedContent);
        if (note.Trashed || SavedLink.From(expectedContent) is not { } saved || WebAddress.Canonical(address) is not { } canonical)
        {
            throw new NoteOperationException(InvalidAddress);
        }
        if (SameAddress(saved.Address, canonical))
        {
            return expectedContent;
        }
        var notes = LinkFiles.Scan(root);
        var inventory = LinkFiles.Inventory(root);
        if (notes.Any(other => !other.Trashed && other.Path != path && SavedLink.From(other.Content) is { } link && SameAddress(link.Address, canonical)))
        {
            throw new NoteOperationException("That address is already saved. Open its existing link instead.");
        }
        var body = WithUrl(WithoutUrl(note.Body, saved.Address), canonical);
        var content = new AppleFrontmatter(note.ReplacingBody(body)).Setting("zerus-link-url", AppleValue.FromText(canonical));
        if (notes.Find(other => other.Path == path)?.Content != expectedContent)
        {
            throw new NoteOperationException("This saved link changed outside Zerus. Reload it before updating its address.");
        }
        var changes = LinkFiles.Reads(notes, other => other.Path == path ? content : null);
        LinkFiles.Apply(root, changes, inventory, "Links or notes changed. Reload before updating this address.");
        History.NoteHistory.RecordSave(root, path, expectedContent, content);
        return content;
    }

    /// <summary>Moves a saved link to Trash (<c>.trash/&lt;path&gt;</c>),
    /// removing it from the index. Returns the Trash path.</summary>
    public static string Trash(string root, string path, string expectedContent)
    {
        if (path.StartsWith(".trash/", StringComparison.Ordinal) || SavedLink.From(expectedContent) is null)
        {
            throw new NoteOperationException("Choose a saved link that is not in Trash.");
        }
        return Relocate(root, path, NoteOperations.AvailablePath(root, ".trash/" + path), expectedContent);
    }

    /// <summary>Restores a trashed saved link to its original path (adding
    /// it back to the index when it returns to <c>.zerus/links/</c>).</summary>
    public static string Restore(string root, string trashedPath, string expectedContent)
    {
        if (!trashedPath.StartsWith(".trash/", StringComparison.Ordinal) || trashedPath.Length <= 7)
        {
            throw new NoteOperationException("Choose a saved link in Trash.");
        }
        return Relocate(root, trashedPath, NoteOperations.AvailablePath(root, trashedPath[7..]), expectedContent);
    }

    private static string Relocate(string root, string from, string to, string expectedContent)
    {
        var bytes = LinkFiles.Bytes(expectedContent);
        var changes = new List<FileChange> { new(to, null, bytes), new(from, bytes, null) };
        VaultTransaction.Apply(root, IncludingIndex(root, changes));
        return to;
    }

    // ---- The shared index (includingSavedLinkIndex) ----

    /// <summary><c>includingSavedLinkIndex</c>: when a change writes a
    /// Markdown file in <c>.zerus/links/</c>, adds <c>.zerus/links.json</c>
    /// (as a read dependency, or updated: removed paths dropped, new saved
    /// links appended). Throws for an index that is not a JSON array of strings.</summary>
    internal static List<FileChange> IncludingIndex(string root, List<FileChange> changes)
    {
        if (IndexUpdate(root, changes.Select(change => (change.Path, change.Writes, change.After is null ? null : LinkFiles.Decode(change.After), change.After is null))) is not { } update)
        {
            return changes;
        }
        return [.. changes, new FileChange(IndexPath, update.Before, update.After)];
    }

    /// <summary>The index change for a set of file changes (path, whether
    /// it writes, new text, deleted), or null when none is needed.</summary>
    internal static (byte[]? Before, byte[]? After)? IndexUpdate(string root, IEnumerable<(string Path, bool Writes, string? After, bool Deleted)> changes)
    {
        var list = changes.ToList();
        if (list.Any(change => change.Path == IndexPath))
        {
            return null;
        }
        var links = list.Where(change => change.Path.StartsWith(Folder + "/", StringComparison.Ordinal) && change.Path.ToLowerInvariant().EndsWith(".md", StringComparison.Ordinal) && change.Writes).ToList();
        if (links.Count == 0)
        {
            return null;
        }
        var bytes = LinkFiles.Read(root, IndexPath);
        var paths = ParseIndex(bytes);
        var next = paths.ToList();
        foreach (var link in links)
        {
            if (link.Deleted)
            {
                next.RemoveAll(path => path == link.Path);
            }
            else if (link.After is { } text && SavedLink.From(text) is not null && !next.Contains(link.Path))
            {
                next.Add(link.Path);
            }
        }
        if (next.SequenceEqual(paths, StringComparer.Ordinal))
        {
            return (bytes, bytes);
        }
        string json;
        try
        {
            json = AppleJson.Write(next.Cast<object?>().ToList(), pretty: true, emptyContainers: true, fractions: false);
        }
        catch (AppleJsonUnsupportedException)
        {
            throw new NoteOperationException("The saved-link index has entries Zerus on Windows can’t rewrite exactly. Use Zerus on Mac or iPhone for this change for now.");
        }
        return (bytes, Encoding.UTF8.GetBytes(json));
    }

    private static List<string> ParseIndex(byte[]? bytes)
    {
        if (bytes is null)
        {
            return [];
        }
        var unsupported = new NoteOperationException("The saved-link index uses an unsupported format. Its bytes and your links are preserved.");
        object? value;
        try
        {
            value = AppleJson.Parse(bytes);
        }
        catch (System.Text.Json.JsonException)
        {
            throw unsupported;
        }
        if (value is not List<object?> items || items.Any(item => item is not string))
        {
            throw unsupported;
        }
        return items.Cast<string>().ToList();
    }

    [GeneratedRegex(@"[\r\n]+")]
    private static partial Regex LineBreaks();
}
