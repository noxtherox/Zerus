namespace Zerus.App.Models;

/// <summary>The vault's visible folders read from disk (for views that
/// have no <see cref="VaultLibrary"/>), in ordinal order.</summary>
internal static class VaultFolders
{
    /// <summary>Every visible vault folder ("/"-separated), skipping hidden
    /// folders and <c>assets</c>.</summary>
    public static List<string> List(string root)
    {
        var result = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            IEnumerable<string> children;
            try
            {
                children = Directory.EnumerateDirectories(pending.Pop());
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var child in children)
            {
                var relative = Path.GetRelativePath(root, child).Replace(Path.DirectorySeparatorChar, '/');
                var name = Path.GetFileName(child);
                if (name.StartsWith('.') || relative == "assets" || new DirectoryInfo(child).LinkTarget is not null) continue;
                result.Add(relative);
                pending.Push(child);
            }
        }
        result.Sort(StringComparer.Ordinal);
        return result;
    }
}
