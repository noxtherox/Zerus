namespace Zerus.Core.Links.Files;

/// <summary>A Files collection row's document lines: the linked file's name
/// (where it is) and its connection (how it is kept).</summary>
public sealed record FileHubRow(string Name, string Connection, string Location, bool Preserved);

/// <summary>
/// The Files collection's rows (NativeFilesView "Documents with notes",
/// with the connection wording of MacFileHubPane): a document icon, the
/// note title, the linked file's name, and its connection with the note's
/// location. A file note whose connection fields are unreadable keeps its
/// row ("File details need attention; note preserved").
/// </summary>
public static class FileHubRows
{
    public const string NeedsAttention = "File details need attention; note preserved";

    /// <summary>The row for the note at <paramref name="path"/>, or null for
    /// a note that is not a file note (no connection and not in <c>.zerus/files</c>).</summary>
    public static FileHubRow? Describe(string path, string content)
    {
        ArgumentNullException.ThrowIfNull(path);
        var hub = FileHub.From(content ?? string.Empty);
        var logical = path.StartsWith(".trash/", StringComparison.Ordinal) ? path[7..] : path;
        var unfiled = logical.StartsWith(FileHubs.Folder + "/", StringComparison.Ordinal);
        if (hub is null && !unfiled) return null;
        var folder = logical.Contains('/', StringComparison.Ordinal) ? logical[..logical.LastIndexOf('/')] : string.Empty;
        var location = path.StartsWith(".trash/", StringComparison.Ordinal) ? "Trash"
            : unfiled ? "Files"
            : folder.Length == 0 ? "Vault root"
            : folder.Replace("/", " › ", StringComparison.Ordinal);
        return hub is null
            ? new FileHubRow(NeedsAttention, "Preserved metadata", location, true)
            : new FileHubRow(hub.Name, Connection(hub), location, false);
    }

    /// <summary>MacFileHubPane's connection label (“this Mac” is “this PC”).</summary>
    public static string Connection(FileHub hub)
    {
        ArgumentNullException.ThrowIfNull(hub);
        return hub.Kind switch
        {
            FileHubKind.Vault => hub.Managed ? "Vault copy" : "Vault file connection",
            FileHubKind.Location => "Folder connection",
            _ => "Original connection on this PC",
        };
    }
}
