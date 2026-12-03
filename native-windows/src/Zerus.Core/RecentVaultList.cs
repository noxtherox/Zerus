namespace Zerus.Core;

/// <summary>
/// Pure edits behind the device-local recent-vault list and New Vault…
/// (macOS <c>MacRecentVaults</c>, <c>MacWorkspace.forgetRecentVault</c> and
/// <c>createVault()</c>). Paths compare case-insensitively, as on Windows;
/// icon keys are the upper-cased path without a trailing separator, the key
/// the WinUI app has always stored in <c>recent-vaults.json</c>.
/// </summary>
public static class RecentVaultList
{
    /// <summary>The name New Vault… suggests (the Mac's save panel default).</summary>
    public const string DefaultName = "Notes";

    /// <summary>The icon key for a vault path.</summary>
    public static string IconKey(string path) => Path.TrimEndingDirectorySeparator(path).ToUpperInvariant();

    /// <summary>Moves <paramref name="path"/> to the front, dropping older
    /// entries beyond <paramref name="limit"/>.</summary>
    public static void Touch(List<string> recents, string path, int limit)
    {
        recents.RemoveAll(existing => existing.Equals(path, StringComparison.OrdinalIgnoreCase));
        recents.Insert(0, path);
        if (recents.Count > limit) recents.RemoveRange(limit, recents.Count - limit);
    }

    /// <summary>Hides a vault from the list and drops its icon. The folder and
    /// its notes are untouched. Returns the removed icon value, so a stored
    /// image can be deleted.</summary>
    public static string? Forget(List<string> recents, IDictionary<string, string> icons, string path)
    {
        recents.RemoveAll(existing => existing.Equals(path, StringComparison.OrdinalIgnoreCase));
        var key = IconKey(path);
        return icons.Remove(key, out var old) ? old : null;
    }

    /// <summary>Why <paramref name="name"/> can't name a new vault folder, or
    /// null when it can.</summary>
    public static string? NameIssue(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0) return "Enter a name for the vault.";
        if (trimmed.Contains('/') || trimmed.Contains('\\')) return "A vault name can't contain / or \\.";
        return PortablePath.Validate(trimmed) switch
        {
            null => null,
            { Kind: PortablePathErrorKind.Absolute or PortablePathErrorKind.UnsafeSegment } => "That name can't be used for a folder.",
            { } error => "The vault name " + error.Message + ".",
        };
    }

    /// <summary>Creates the new, empty vault folder <paramref name="name"/>
    /// inside <paramref name="location"/> and returns its full path. Like the
    /// Mac, nothing else is written: opening the folder makes it a vault. An
    /// existing file or folder of that name is never reused.</summary>
    /// <exception cref="NoteOperationException">The name is invalid, the
    /// location is missing, or the name is taken.</exception>
    public static string Create(string location, string name)
    {
        if (NameIssue(name) is { } issue) throw new NoteOperationException(issue);
        if (!Directory.Exists(location)) throw new NoteOperationException("The location for the new vault no longer exists.");
        var path = Path.Combine(Path.GetFullPath(location), name.Trim());
        if (Directory.Exists(path) || File.Exists(path)) throw new NoteOperationException($"“{name.Trim()}” already exists in this location. Choose another name.");
        try
        {
            Directory.CreateDirectory(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new NoteOperationException("The vault folder could not be created. " + error.Message);
        }
        return path;
    }
}
