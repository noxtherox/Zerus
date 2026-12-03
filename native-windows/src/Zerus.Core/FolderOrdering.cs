namespace Zerus.Core;

/// <summary>
/// Sidebar folder order (macOS <c>MacFolderOrdering</c>): local to this PC
/// and vault. Folders listed in the preference come first among their
/// siblings, in that order; the rest follow by name (ordinal, like Swift
/// <c>&lt;</c>). Children always travel with their folder.
/// </summary>
public sealed class FolderOrdering
{
    public List<string> Ordered { get; } = [];
    private readonly Dictionary<string, (string? Previous, string? Next)> _neighbors = new(StringComparer.Ordinal);

    public FolderOrdering(IEnumerable<string> folders, IReadOnlyList<string> preference)
    {
        var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < preference.Count; index++) ranks.TryAdd(preference[index], index);
        var unique = folders.Where(folder => folder.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        var children = unique.GroupBy(Parent, StringComparer.Ordinal).ToDictionary(group => group.Key, group =>
        {
            var level = group.ToList();
            level.Sort((a, b) =>
            {
                var (ar, br) = (ranks.GetValueOrDefault(a, int.MaxValue), ranks.GetValueOrDefault(b, int.MaxValue));
                return ar == br ? string.CompareOrdinal(a, b) : ar.CompareTo(br);
            });
            for (var index = 0; index < level.Count; index++)
            {
                _neighbors[level[index]] = (index > 0 ? level[index - 1] : null, index + 1 < level.Count ? level[index + 1] : null);
            }
            return level;
        }, StringComparer.Ordinal);
        void Append(string parent)
        {
            if (!children.TryGetValue(parent, out var level)) return;
            foreach (var child in level)
            {
                Ordered.Add(child);
                Append(child);
            }
        }
        Append(string.Empty);
    }

    public (string? Previous, string? Next) Neighbors(string folder) => _neighbors.GetValueOrDefault(folder);

    public static string Parent(string path) => path.LastIndexOf('/') is var slash and >= 0 ? path[..slash] : string.Empty;

    public static bool Within(string path, string parent) => path == parent || path.StartsWith(parent + "/", StringComparison.Ordinal);

    /// <summary><c>reorderFolder</c>: the new full order after moving
    /// <paramref name="source"/> (with its children) before or after its
    /// sibling <paramref name="target"/>; null when the move is not allowed
    /// or changes nothing.</summary>
    public List<string>? Reordered(string source, string target, bool before)
    {
        if (source == target || !Ordered.Contains(source) || !Ordered.Contains(target) || Parent(source) != Parent(target)) return null;
        var moving = Ordered.Where(path => Within(path, source)).ToList();
        var next = Ordered.Where(path => !Within(path, source)).ToList();
        var index = next.IndexOf(target);
        if (index < 0) return null;
        var insertion = before ? index : next.FindLastIndex(path => Within(path, target)) + 1;
        next.InsertRange(insertion, moving);
        return next.SequenceEqual(Ordered, StringComparer.Ordinal) ? null : next;
    }

    /// <summary><c>dropFolder</c>: dropping on a row above moves before it, below moves after it.</summary>
    public List<string>? Dropped(string source, string target)
    {
        var (from, to) = (Ordered.IndexOf(source), Ordered.IndexOf(target));
        return from < 0 || to < 0 ? null : Reordered(source, target, before: from > to);
    }
}
