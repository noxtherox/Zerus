using System.Text.Json.Serialization;
using Zerus.Core;

namespace Zerus.App.Models;

/// <summary>
/// Warm start (macOS <c>MacStartupCache</c>): the last scan of a vault
/// (note paths, modification times and complete UTF-8 contents, plus the
/// folder list) kept on this PC under <c>startup\&lt;vault key&gt;.json</c>. A
/// vault opens from it instantly and is then reconciled with the disk in
/// the background. The cache is disposable device state: it is only used
/// when the vault folder still has the same identity (creation time), and
/// nothing read from it is ever a save baseline — the editor always reads
/// the note from disk.
/// </summary>
internal static class StartupCache
{
    private const int Version = 1;
    private const long MaximumBodyChars = 64L * 1024 * 1024;

    private static string? FilePath(string root) => DeviceStore.PathFor("startup", DeviceStore.VaultKey(root) + ".json");

    /// <summary>The vault folder's identity: full path and creation time.</summary>
    private static string? Identity(string root)
    {
        try
        {
            var info = new DirectoryInfo(root);
            return info.Exists ? Path.GetFullPath(root).ToUpperInvariant() + "|" + info.CreationTimeUtc.Ticks : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The cached notes and folders, or null on any miss.</summary>
    public static (List<ScannedNote> Notes, List<string> Folders)? Load(string root)
    {
        var payload = DeviceStore.Read(FilePath(root), StartupJsonContext.Default.StartupPayload);
        if (payload is null || payload.Version != Version || payload.Identity != Identity(root))
        {
            return null;
        }
        var notes = new List<ScannedNote>(payload.Notes.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var note in payload.Notes)
            {
                if (!Valid(note.Path) || !note.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && !note.Path.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase) || !seen.Add(note.Path))
                {
                    return null;
                }
                notes.Add(Vault.FromContent(root, note.Path, note.Content, note.Modified));
            }
        }
        catch (Exception error) when (error is ArgumentException or FormatException or InvalidOperationException)
        {
            return null;
        }
        return payload.Folders.All(Valid) ? (notes, payload.Folders) : null;
    }

    private static bool Valid(string path) =>
        path.Length is > 0 and < 4096 && !path.StartsWith('/') && !path.Contains('\\', StringComparison.Ordinal)
        && !path.Split('/').Any(part => part is "" or "." or "..");

    /// <summary>Stores the vault's current scan (on a background thread).</summary>
    public static void Store(string root, IReadOnlyList<ScannedNote> notes, IReadOnlyList<string> folders)
    {
        if (FilePath(root) is not { } path || Identity(root) is not { } identity)
        {
            return;
        }
        long size = 0;
        var records = new List<CachedNote>(notes.Count);
        foreach (var note in notes.OrderBy(note => note.Path, StringComparer.Ordinal))
        {
            size += note.Content.Length;
            if (size > MaximumBodyChars)
            {
                Invalidate(root);
                return;
            }
            records.Add(new CachedNote(note.Path, note.Content, note.UpdatedAtMs));
        }
        DeviceStore.Write(path, new StartupPayload(Version, identity, records, [.. folders]), StartupJsonContext.Default.StartupPayload);
    }

    public static void Invalidate(string root)
    {
        try
        {
            if (FilePath(root) is { } path) File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }
}

internal sealed record CachedNote(string Path, string Content, long Modified);

internal sealed record StartupPayload(int Version, string Identity, List<CachedNote> Notes, List<string> Folders);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(StartupPayload))]
internal sealed partial class StartupJsonContext : JsonSerializerContext;
