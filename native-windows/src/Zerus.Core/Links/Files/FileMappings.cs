using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Zerus.Core.Links.Files;

/// <summary>
/// This device's access to linked documents outside the vault: the folder
/// each shared file location maps to, and files located for individual
/// connections (Windows equivalent of <c>NativeFileMappings</c>, which keeps
/// security-scoped bookmarks per vault in Application Support). Nothing here
/// is written into the vault.
/// <para>
/// Stored in <c>&lt;device directory&gt;/Files/&lt;sha256 of the vault path&gt;/mappings.json</c>
/// as <c>{"version":1,"root":…,"files":{id:path},"locations":{id:folder}}</c>
/// (the WinUI app passes <c>%LOCALAPPDATA%\Zerus\WinUI</c>). Unlike Apple
/// bookmarks, plain paths do not follow a renamed vault or moved file.
/// </para>
/// </summary>
public sealed class FileMappings
{
    private static readonly Lock Gate = new();

    public FileMappings(string deviceDirectory, string vaultRoot)
    {
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(vaultRoot));
        var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Root.ToUpperInvariant())));
        StoragePath = Path.Combine(deviceDirectory, "Files", key, "mappings.json");
    }

    public string Root { get; }

    public string StoragePath { get; }

    /// <summary>The file located on this device for a connection, if any.</summary>
    public string? LocatedFile(string hubId) => Read().Files.GetValueOrDefault(hubId);

    /// <summary>The folder this device maps a location to, if any.</summary>
    public string? LocationFolder(string locationId) => Read().Locations.GetValueOrDefault(locationId);

    /// <summary>Records (or with null forgets) the file this device uses for
    /// a connection; it overrides the shared reference on this device.</summary>
    public void Locate(string hubId, string? filePath)
    {
        if (filePath is not null && !File.Exists(filePath))
        {
            throw new NoteOperationException("Choose an available document rather than a folder or package.");
        }
        Update(state =>
        {
            if (filePath is null) state.Files.Remove(hubId);
            else state.Files[hubId] = Path.GetFullPath(filePath);
        });
    }

    /// <summary>Maps (or with null unmaps) a shared location to a folder on this device.</summary>
    public void MapLocation(string locationId, string? folder)
    {
        if (folder is not null && !Directory.Exists(folder))
        {
            throw new NoteOperationException("Choose a folder for this file location.");
        }
        Update(state =>
        {
            if (folder is null) state.Locations.Remove(locationId);
            else state.Locations[locationId] = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        });
    }

    /// <summary>
    /// <c>resolve</c>: the full path of the document a connection names on
    /// this device: a located file first, else the vault file or the file
    /// under the mapped location (neither may escape its folder through a
    /// link). Throws <see cref="NoteOperationException"/> with the Apple
    /// messages when it needs locating or mapping.
    /// </summary>
    public string Resolve(FileHub hub)
    {
        ArgumentNullException.ThrowIfNull(hub);
        if (LocatedFile(hub.Id) is { } located)
        {
            return Available(located);
        }
        switch (hub.Kind)
        {
            case FileHubKind.Vault:
                if (hub.Path is null)
                {
                    throw new NoteOperationException("This file needs a valid vault path.");
                }
                return Available(Confined(Root, hub.Path));
            case FileHubKind.Location:
                if (hub.LocationId is not { } id || hub.Path is null || LocationFolder(id) is not { } folder)
                {
                    throw new NoteOperationException("Map this file's folder in File locations, or locate this document on the device.");
                }
                return Available(Confined(folder, hub.Path));
            default:
                throw new NoteOperationException("Locate this document on this device. The shared note keeps its original connection details.");
        }
    }

    /// <summary>
    /// <c>reference(for:id:locations:)</c>: the portable connection for a
    /// chosen file: <c>vault</c> inside the vault, else <c>location</c> under
    /// the most specific mapped location, else <c>local</c>.
    /// </summary>
    public FileHub Reference(string filePath, string id, IEnumerable<FileLocation> locations)
    {
        var name = Path.GetFileName(filePath);
        if (RelativeInside(filePath, Root) is { } path)
        {
            return new FileHub(id, name, FileHubKind.Vault, path);
        }
        (string Id, string Path, int Length)? best = null;
        foreach (var location in locations)
        {
            if (LocationFolder(location.Id) is { } folder && RelativeInside(filePath, folder) is { } relative && (best is null || folder.Length > best.Value.Length))
            {
                best = (location.Id, relative, folder.Length);
            }
        }
        return best is { } match ? new FileHub(id, name, FileHubKind.Location, match.Path, match.Id) : new FileHub(id, name, FileHubKind.Local);
    }

    /// <summary><c>promotion</c>: the vault or location reference for a
    /// <c>local</c> connection whose located file is now inside the vault or
    /// a mapped location, else null.</summary>
    public FileHub? Promotion(FileHub hub, IEnumerable<FileLocation> locations)
    {
        ArgumentNullException.ThrowIfNull(hub);
        if (hub.Kind != FileHubKind.Local || LocatedFile(hub.Id) is not { } file || !File.Exists(file))
        {
            return null;
        }
        var promoted = Reference(file, hub.Id, locations);
        return promoted.Kind == FileHubKind.Local ? null : promoted;
    }

    // ---- Paths ----

    /// <summary>The path with every symbolic link or junction along it resolved.</summary>
    public static string CanonicalPath(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? string.Empty;
        var current = root;
        var parts = full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index < parts.Length; index++)
        {
            current = Path.Combine(current, parts[index]);
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (info.Exists && info.LinkTarget is not null && info.ResolveLinkTarget(returnFinalTarget: true) is { } target)
            {
                current = CanonicalPath(target.FullName);
            }
        }
        return Path.TrimEndingDirectorySeparator(current);
    }

    private static string? RelativeInside(string filePath, string folder)
    {
        string canonical, prefix;
        try
        {
            canonical = CanonicalPath(filePath);
            prefix = CanonicalPath(folder) + Path.DirectorySeparatorChar;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
        return canonical.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? FileHub.Relative(canonical[prefix.Length..].Replace(Path.DirectorySeparatorChar, '/'))
            : null;
    }

    /// <summary><c>confinedPath</c>: <paramref name="relative"/> under
    /// <paramref name="folder"/>, refusing a result that leaves it.</summary>
    private static string Confined(string folder, string relative)
    {
        if (FileHub.Relative(relative) is null)
        {
            throw new NoteOperationException("This file path is outside its folder.");
        }
        var full = Path.Combine(folder, relative.Replace('/', Path.DirectorySeparatorChar));
        if (RelativeInside(full, folder) is null)
        {
            throw new NoteOperationException("This file path is outside its folder.");
        }
        return full;
    }

    private static string Available(string path)
    {
        if (Directory.Exists(path))
        {
            throw new NoteOperationException("Choose an available document rather than a folder or package.");
        }
        if (!File.Exists(path))
        {
            throw new NoteOperationException("This document is unavailable on this device. Locate it again, or map its folder in File locations.");
        }
        return path;
    }

    // ---- Storage ----

    private sealed record State(Dictionary<string, string> Files, Dictionary<string, string> Locations);

    private State Read()
    {
        lock (Gate)
        {
            return ReadUnlocked();
        }
    }

    private State ReadUnlocked()
    {
        var state = new State(new Dictionary<string, string>(StringComparer.Ordinal), new Dictionary<string, string>(StringComparer.Ordinal));
        var info = new FileInfo(StoragePath);
        if (!info.Exists)
        {
            return state;
        }
        var unsupported = new NoteOperationException("Saved file access uses an unsupported format. Its original data is preserved.");
        if (info.LinkTarget is not null)
        {
            throw unsupported;
        }
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(StoragePath));
            var value = document.RootElement;
            if (!value.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number || version.GetInt32() != 1)
            {
                throw unsupported;
            }
            foreach (var (name, target) in new[] { ("files", state.Files), ("locations", state.Locations) })
            {
                if (!value.TryGetProperty(name, out var map))
                {
                    continue;
                }
                if (map.ValueKind != JsonValueKind.Object)
                {
                    throw unsupported;
                }
                foreach (var property in map.EnumerateObject())
                {
                    target[property.Name] = property.Value.GetString() ?? throw unsupported;
                }
            }
            return state;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
        {
            throw unsupported;
        }
    }

    private void Update(Action<State> change)
    {
        lock (Gate)
        {
            var state = ReadUnlocked();
            change(state);
            Directory.CreateDirectory(Path.GetDirectoryName(StoragePath)!);
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteNumber("version", 1);
                writer.WriteString("root", Root);
                foreach (var (name, map) in new[] { ("files", state.Files), ("locations", state.Locations) })
                {
                    writer.WriteStartObject(name);
                    foreach (var pair in map.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                    {
                        writer.WriteString(pair.Key, pair.Value);
                    }
                    writer.WriteEndObject();
                }
                writer.WriteEndObject();
            }
            VaultTransaction.WriteAtomic(StoragePath, stream.ToArray());
        }
    }
}
