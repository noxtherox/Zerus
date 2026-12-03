using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Zerus.Core.Editing;

/// <summary>
/// Copied Markdown together with the local files it shows (port of
/// <c>NativeClipboardFragment</c> and <c>VaultFiles.clipboardFragment</c>/
/// <c>importClipboard</c>), so images keep working when pasted into a note
/// in another folder or another vault. Serialized as the Apple JSON shape
/// (<c>version</c>, <c>markdown</c>, <c>vault</c>, <c>resources</c> with
/// base64 <c>bytes</c>) under the <see cref="Format"/> clipboard format.
/// </summary>
public sealed class ClipboardFragment
{
    public const string Format = "com.zerus.notes.markdown-fragment";
    public const int Limit = 50 * 1024 * 1024;

    public sealed record Resource(string Reference, string? Path, string Name, byte[]? Bytes);

    public ClipboardFragment(string markdown, string? vault, IReadOnlyList<Resource> resources)
    {
        Markdown = markdown;
        Vault = vault;
        Resources = resources;
    }

    public string Markdown { get; }
    public string? Vault { get; }
    public IReadOnlyList<Resource> Resources { get; }

    /// <summary>NativeClipboardFragment.vaultID: SHA-256 of the vault's full path.</summary>
    public static string VaultId(string root) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(root)))));

    /// <summary>NativeClipboardFragment.includesLocalResources: every local
    /// file the Markdown shows was read, and every resource is one it shows.
    /// A copy whose attachment is missing has a resource without bytes.</summary>
    public bool IncludesLocalResources
    {
        get
        {
            var references = Resources.Select(resource => resource.Reference).ToHashSet(StringComparer.Ordinal);
            return LocalReferences(Markdown, includeNoteFiles: false).All(references.Contains)
                && references.IsSubsetOf(LocalReferences(Markdown, includeNoteFiles: true))
                && Resources.All(resource => resource.Bytes is not null);
        }
    }

    /// <summary>The Mac's refusal to copy or cut a selection whose attachment is missing.</summary>
    public const string MissingAttachment = "A selected attachment is unavailable. The selection and clipboard are unchanged. Locate its file or select only the text before copying.";

    /// <summary>The Mac's refusal to paste such a copy outside Markdown source.</summary>
    public const string MissingResources = "Copied local resources were not included. Paste into Markdown source to retain those references, or copy their files too.";

    /// <summary>MarkdownResources.localReferences: destinations of links and
    /// images (HTML only for images) that are relative paths without a
    /// scheme; note files only with <paramref name="includeNoteFiles"/> or as images.</summary>
    internal static HashSet<string> LocalReferences(string markdown, bool includeNoteFiles)
    {
        var references = new HashSet<string>(StringComparer.Ordinal);
        foreach (var link in MoveMarkdown.Links(markdown))
        {
            if (link.Kind == MoveLinkKind.Wiki || (link.Kind == MoveLinkKind.Html && !link.Image)) continue;
            if (IsLocal(link.Value, link.Image, includeNoteFiles)) references.Add(link.Value);
        }
        return references;
    }

    private static bool IsLocal(string reference, bool image, bool includeNoteFiles)
    {
        var cut = reference.IndexOfAny(['?', '#']);
        var path = cut >= 0 ? reference[..cut] : reference;
        var colon = path.IndexOf(':', StringComparison.Ordinal);
        var slash = path.IndexOf('/', StringComparison.Ordinal);
        if (colon > 0 && (slash < 0 || colon < slash) && char.IsAsciiLetter(path[0]) && path[..colon].All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.')) return false;
        if (path.Length == 0 || path.StartsWith('/')) return false;
        var extension = System.IO.Path.GetExtension(path).ToLowerInvariant();
        return image || includeNoteFiles || extension is not (".md" or ".markdown");
    }

    /// <summary>Local, non-note files referenced by <paramref name="markdown"/>
    /// (relative to <paramref name="notePath"/>), read now. A file that can't
    /// be found is kept as a resource without bytes, so the copy can be
    /// refused (<see cref="IncludesLocalResources"/>).</summary>
    public static ClipboardFragment Create(string root, string notePath, string markdown)
    {
        if (Encoding.UTF8.GetByteCount(markdown) > Limit) throw new IOException("Copy a selection smaller than 50 MB.");
        var size = Encoding.UTF8.GetByteCount(markdown);
        var resources = new List<Resource>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var fullRoot = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(root));
        foreach (var link in MoveMarkdown.Links(markdown))
        {
            if (link.Kind == MoveLinkKind.Wiki || (link.Kind == MoveLinkKind.Html && !link.Image) || !seen.Add(link.Value)) continue;
            var location = VaultFiles.ResourceCandidates(link.Value, notePath, root).FirstOrDefault(File.Exists);
            if (location is null)
            {
                // A missing local file (NativeClipboard: a resource without bytes).
                if (IsLocal(link.Value, link.Image, includeNoteFiles: false))
                {
                    var name = link.Value.Split('?', '#')[0];
                    name = name[(name.LastIndexOf('/') + 1)..];
                    resources.Add(new Resource(link.Value, null, name.Length == 0 ? "Attachment" : name, null));
                }
                continue;
            }
            if (System.IO.Path.GetExtension(location).ToLowerInvariant() is ".md" or ".markdown") continue;
            var bytes = File.ReadAllBytes(location);
            size += bytes.Length;
            if (size > Limit) throw new IOException("Copy a selection with less than 50 MB of attachments.");
            var relative = System.IO.Path.GetRelativePath(fullRoot, location).Replace('\\', '/');
            resources.Add(new Resource(link.Value, relative, System.IO.Path.GetFileName(location), bytes));
        }
        return new ClipboardFragment(markdown, VaultId(root), resources);
    }

    /// <summary>The Markdown to paste into <paramref name="notePath"/>: files
    /// already in this vault's <c>assets/</c> or <c>.zerus/attachments/</c> are
    /// reused, others are copied to <c>assets/&lt;uuid&gt;-name</c>, and the
    /// references are rewritten to vault-root paths.</summary>
    public string Import(string root, string notePath)
    {
        _ = notePath;
        var sameVault = Vault == VaultId(root);
        var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
        var created = new List<string>();
        try
        {
            foreach (var resource in Resources)
            {
                if (resource.Bytes is null) continue;
                string path;
                if (sameVault && resource.Path is { } existing
                    && (existing.StartsWith("assets/", StringComparison.Ordinal) || existing.StartsWith(".zerus/attachments/", StringComparison.Ordinal))
                    && File.Exists(System.IO.Path.Combine(root, existing)) && File.ReadAllBytes(System.IO.Path.Combine(root, existing)).AsSpan().SequenceEqual(resource.Bytes))
                {
                    path = existing;
                }
                else
                {
                    var name = string.Concat(resource.Name.Select(c => c is '/' or '\\' or ':' or '<' or '>' or '"' or '|' or '?' or '*' || char.IsControl(c) ? '-' : c)).Trim(' ', '.');
                    path = NoteOperations.ImportAsset(root, name.Length == 0 ? "Attachment" : name, resource.Bytes);
                    created.Add(path);
                }
                var suffix = resource.Reference.IndexOfAny(['?', '#']) is var cut and >= 0 ? resource.Reference[cut..] : string.Empty;
                replacements[resource.Reference] = NoteOperations.EncodedPath(path) + suffix;
            }
        }
        catch
        {
            foreach (var path in created)
            {
                try { File.Delete(System.IO.Path.Combine(root, path)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            throw;
        }
        var markdown = Markdown;
        foreach (var link in MoveMarkdown.Links(markdown).Where(link => link.Kind != MoveLinkKind.Wiki).OrderByDescending(link => link.Start))
        {
            if (replacements.TryGetValue(link.Value, out var replacement))
            {
                markdown = markdown.Remove(link.Start, link.Length).Insert(link.Start, link.Replacement(replacement));
            }
        }
        return markdown;
    }

    public string ToJson()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteString("markdown", Markdown);
            if (Vault is not null) writer.WriteString("vault", Vault);
            writer.WriteStartArray("resources");
            foreach (var resource in Resources)
            {
                writer.WriteStartObject();
                writer.WriteString("reference", resource.Reference);
                if (resource.Path is not null) writer.WriteString("path", resource.Path);
                writer.WriteString("name", resource.Name);
                if (resource.Bytes is not null) writer.WriteBase64String("bytes", resource.Bytes);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Reads a fragment; null when the data isn't a valid version-1 fragment.</summary>
    public static ClipboardFragment? FromJson(string json)
    {
        if (json.Length > Limit * 3 / 2) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.GetProperty("version").GetInt32() != 1) return null;
            var resources = new List<Resource>();
            foreach (var item in root.GetProperty("resources").EnumerateArray())
            {
                resources.Add(new Resource(
                    item.GetProperty("reference").GetString()!,
                    item.TryGetProperty("path", out var path) ? path.GetString() : null,
                    item.GetProperty("name").GetString()!,
                    item.TryGetProperty("bytes", out var bytes) ? bytes.GetBytesFromBase64() : null));
            }
            if (resources.Count > 1000 || resources.Select(resource => resource.Reference).Distinct(StringComparer.Ordinal).Count() != resources.Count) return null;
            return new ClipboardFragment(root.GetProperty("markdown").GetString()!, root.TryGetProperty("vault", out var vault) ? vault.GetString() : null, resources);
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }
}
