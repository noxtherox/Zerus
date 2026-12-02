namespace Zerus.Core;

public enum PortablePathErrorKind
{
    Absolute,
    UnsafeSegment,
    InvalidCharacter,
    InvalidEnding,
    ReservedName,
}

public sealed record PortablePathError(PortablePathErrorKind Kind, string? Segment = null)
{
    public string Message => Kind switch
    {
        PortablePathErrorKind.Absolute => "path must be relative to the vault",
        PortablePathErrorKind.UnsafeSegment => "path contains an empty, current-directory, or parent-directory segment",
        PortablePathErrorKind.InvalidCharacter => $"'{Segment}' contains characters that are not portable across supported platforms",
        PortablePathErrorKind.InvalidEnding => $"'{Segment}' cannot end with a space or period",
        PortablePathErrorKind.ReservedName => $"'{Segment}' is a reserved Windows filename",
        _ => Kind.ToString(),
    };

    public override string ToString() => Message;
}

/// <summary>Port of <c>zerus-core/src/path.rs</c>.</summary>
public static class PortablePath
{
    private static readonly HashSet<string> WindowsReservedNames =
    [
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8",
        "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    ];

    /// <summary>Validates a vault-relative path against the common macOS,
    /// Windows, and Linux filename subset. Returns null when the path is valid.</summary>
    public static PortablePathError? Validate(string path)
    {
        if (path.Length == 0
            || path.StartsWith('/')
            || path.StartsWith(@"\\", StringComparison.Ordinal)
            || (path.Length > 1 && path[1] == ':'))
        {
            return new PortablePathError(PortablePathErrorKind.Absolute);
        }

        foreach (var segment in path.Split('/', '\\'))
        {
            if (segment is "" or "." or "..")
            {
                return new PortablePathError(PortablePathErrorKind.UnsafeSegment);
            }
            if (segment.Any(character => char.IsControl(character) || "<>:\"|?*".Contains(character)))
            {
                return new PortablePathError(PortablePathErrorKind.InvalidCharacter, segment);
            }
            if (segment.EndsWith(' ') || segment.EndsWith('.'))
            {
                return new PortablePathError(PortablePathErrorKind.InvalidEnding, segment);
            }
            var stem = RustText.AsciiUpper(segment.Split('.')[0]);
            if (WindowsReservedNames.Contains(stem))
            {
                return new PortablePathError(PortablePathErrorKind.ReservedName, segment);
            }
        }
        return null;
    }

    /// <summary>Returns groups of otherwise distinct paths that collide on a
    /// case-insensitive filesystem. Groups and their members are sorted.</summary>
    public static List<List<string>> FindCaseInsensitiveCollisions(IEnumerable<string> paths)
    {
        var groups = new SortedDictionary<string, List<string>>(ScalarOrdinalComparer.Instance);
        foreach (var path in paths)
        {
            var key = path.Replace('\\', '/').ToLowerInvariant();
            if (!groups.TryGetValue(key, out var group))
            {
                groups[key] = group = [];
            }
            group.Add(path);
        }
        var result = new List<List<string>>();
        foreach (var group in groups.Values)
        {
            var members = group.Distinct().ToList();
            members.Sort(ScalarOrdinalComparer.Instance);
            if (members.Count > 1)
            {
                result.Add(members);
            }
        }
        return result;
    }
}
