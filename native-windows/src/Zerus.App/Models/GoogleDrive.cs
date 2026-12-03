namespace Zerus.App.Models;

/// <summary>
/// Google Drive for desktop on this PC. Like the Mac, Drive folders are
/// ordinary file locations mapped per device (the macOS app has no Drive API;
/// only iOS writes <c>driveFolders</c>), so Zerus never talks to Google: it
/// recognises the Drive for desktop folders on disk — the virtual drive whose
/// volume is labelled "Google Drive" (streaming), <c>%USERPROFILE%\My Drive</c>
/// (mirroring) and <c>%USERPROFILE%\Google Drive</c> (Backup and Sync) — to
/// label mapped folders "Google Drive · name" and offer its folders to map.
/// UI tests set <c>ZERUS_TEST_GOOGLE_DRIVE</c> to a scratch folder instead.
/// </summary>
internal static class GoogleDrive
{
    /// <summary>Folders that hold the user's Drive content ("My Drive", "Shared drives").</summary>
    public static List<string> Roots()
    {
        var roots = new List<string>();
        if (App.Automation)
        {
            if (Environment.GetEnvironmentVariable("ZERUS_TEST_GOOGLE_DRIVE") is { Length: > 0 } scratch && Directory.Exists(scratch)) roots.Add(Path.GetFullPath(scratch));
            return roots;
        }
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.IsReady && string.Equals(drive.VolumeLabel, "Google Drive", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var name in new[] { "My Drive", "Shared drives" })
                    {
                        var folder = Path.Combine(drive.RootDirectory.FullName, name);
                        if (Directory.Exists(folder)) roots.Add(folder);
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var name in new[] { "My Drive", "Google Drive" })
        {
            var folder = Path.Combine(profile, name);
            if (Directory.Exists(folder)) roots.Add(folder);
        }
        return roots;
    }

    /// <summary>"Google Drive · name" for a folder inside Drive, else null.</summary>
    public static string? Label(string folder, IReadOnlyList<string> roots)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        foreach (var root in roots)
        {
            var relative = Path.GetRelativePath(root, full);
            if (relative == "." || (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative)))
            {
                return "Google Drive · " + (relative == "." ? Path.GetFileName(root) : Path.GetFileName(full));
            }
        }
        return null;
    }

    /// <summary>Each root and its top-level folders (at most 100 per root), for mapping.</summary>
    public static List<(string Label, string Path)> Folders(IReadOnlyList<string> roots)
    {
        var result = new List<(string, string)>();
        foreach (var root in roots)
        {
            result.Add((Path.GetFileName(root), root));
            try
            {
                foreach (var child in Directory.EnumerateDirectories(root).Where(path => !Path.GetFileName(path).StartsWith('.')).Order(StringComparer.CurrentCultureIgnoreCase).Take(100))
                {
                    result.Add((Path.GetFileName(root) + " › " + Path.GetFileName(child), child));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
        return result;
    }
}
