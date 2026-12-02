using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Zerus.Core.History;

/// <summary>
/// Port of the pure parts of <c>NativeHistory</c>
/// (native-ios/Sources/NativeHistory.swift): hashes, the metadata-free view
/// used to decide whether a save is a real edit, UTF-16 deltas, checkpoint
/// family retention and the image links a version captures.
/// </summary>
internal static partial class HistoryText
{
    public const string NotesFolder = ".zerus/history/notes/";
    public const string BlobsFolder = ".zerus/history/blobs/";
    public const string SettingsPath = ".zerus/history-settings.json";

    /// <summary>Lowercase hex SHA-256 of the exact UTF-8 bytes.</summary>
    public static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static string Hash(string text) => Hash(Encoding.UTF8.GetBytes(text));

    public static bool Identity(string value) => IdentityPattern().IsMatch(value);

    public static bool IsHash(string? value) => value is not null && HashPattern().IsMatch(value);

    /// <summary>Swift <c>String ==</c>: canonical equivalence.</summary>
    public static bool SwiftEquals(string left, string right)
    {
        if (string.Equals(left, right, StringComparison.Ordinal))
        {
            return true;
        }
        try
        {
            return string.Equals(left.Normalize(NormalizationForm.FormD), right.Normalize(NormalizationForm.FormD), StringComparison.Ordinal);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool IsZerusKey(string key) => key.ToLowerInvariant().StartsWith("zerus-", StringComparison.Ordinal);

    /// <summary><c>NativeHistory.stripped</c>: the note without app-owned
    /// <c>zerus-*</c> properties; an emptied header disappears.</summary>
    public static string Stripped(string text)
    {
        var parsed = new AppleFrontmatter(text);
        var result = new StringBuilder(text);
        foreach (var entry in parsed.Entries.Where(entry => IsZerusKey(entry.Key)).OrderByDescending(entry => entry.Start))
        {
            result.Remove(entry.Start, entry.Length);
        }
        var next = result.ToString();
        var front = new AppleFrontmatter(next);
        var header = next[front.BomLength..front.HeaderLength];
        return header.Trim('-', '.', ' ', '\r', '\n').Length == 0
            ? next[..front.BomLength] + next[front.HeaderLength..]
            : next;
    }

    /// <summary><c>NativeHistory.preservingMetadata</c>: the historical text
    /// with today's raw <c>zerus-*</c> lines (identity, pin, archive and any
    /// foreign app-owned metadata) instead of its own.</summary>
    public static string PreservingMetadata(string historical, string current)
    {
        var old = new AppleFrontmatter(historical);
        var live = new AppleFrontmatter(current);
        var output = new StringBuilder(historical);
        foreach (var entry in old.Entries.Where(entry => IsZerusKey(entry.Key)).OrderByDescending(entry => entry.Start))
        {
            output.Remove(entry.Start, entry.Length);
        }
        var content = output.ToString();
        var metadata = string.Concat(live.Entries.Where(entry => IsZerusKey(entry.Key)).Select(entry => current.Substring(entry.Start, entry.Length)));
        if (metadata.Length > 0)
        {
            var target = new AppleFrontmatter(content);
            content = !target.HasHeader
                ? content[..target.BomLength] + "---" + live.Newline + metadata + "---" + live.Newline + content[target.HeaderLength..]
                : content.Insert(target.ClosingOffset, metadata);
        }
        return content;
    }

    /// <summary><c>NativeHistory.delta</c>, in UTF-16 code units like the
    /// web and Apple apps, widened so no surrogate pair is split.</summary>
    public static (int Start, string Removed, string Inserted) Delta(string before, string after)
    {
        int start = 0, endA = before.Length, endB = after.Length;
        while (start < Math.Min(before.Length, after.Length) && before[start] == after[start]) start++;
        if (start > 0 && start < before.Length && char.IsLowSurrogate(before[start])) start--;
        while (endA > start && endB > start && before[endA - 1] == after[endB - 1])
        {
            endA--;
            endB--;
        }
        if (endA < before.Length && endA > start && char.IsLowSurrogate(before[endA]))
        {
            endA++;
            endB++;
        }
        return (start, before[start..endA], after[start..endB]);
    }

    /// <summary><c>NativeHistory.integer</c>: a non-negative integral
    /// JSON number (never a boolean).</summary>
    public static int? Integer(object? value)
    {
        if (value is not AppleJsonNumber number
            || !double.TryParse(number.Raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            || !double.IsFinite(parsed) || parsed < 0 || parsed >= int.MaxValue || parsed != Math.Floor(parsed))
        {
            return null;
        }
        return (int)parsed;
    }

    public static string Apply(Dictionary<string, object?> delta, string parent)
    {
        if (Integer(delta.GetValueOrDefault("start")) is not { } start
            || delta.GetValueOrDefault("removed") is not string removed
            || delta.GetValueOrDefault("inserted") is not string inserted)
        {
            throw new HistoryException("Unsupported history delta.");
        }
        if (start > parent.Length || removed.Length > parent.Length - start
            || !parent.AsSpan(start, removed.Length).SequenceEqual(removed))
        {
            throw new HistoryException("History delta does not match its parent.");
        }
        var text = string.Concat(parent.AsSpan(0, start), inserted, parent.AsSpan(start + removed.Length));
        if (!WellFormed(text))
        {
            throw new HistoryException("History delta splits a Unicode character.");
        }
        return text;
    }

    public static bool WellFormed(string text)
    {
        for (var index = 0; index < text.Length; index++)
        {
            if (char.IsHighSurrogate(text[index]) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
            {
                index++;
            }
            else if (char.IsSurrogate(text[index]))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary><c>NativeHistory.prunedPaths</c>: keeps the newest
    /// <paramref name="limit"/> unkept checkpoint families, every kept
    /// version with its ancestry to the nearest checkpoint, and the chains
    /// of <paramref name="preserving"/>.</summary>
    public static HashSet<string> PrunedPaths(IReadOnlyList<HistoryRecord> versions, int limit, IReadOnlyCollection<string>? preserving = null)
    {
        var checkpoints = versions.Where(version => version.Checkpoint && !version.Kept)
            .OrderByDescending(version => version.Timestamp, StringComparer.Ordinal).ToList();
        if (checkpoints.Count <= limit)
        {
            return [];
        }
        var retained = checkpoints.Take(limit).Select(version => version.Id).ToHashSet(StringComparer.Ordinal);
        var byId = new Dictionary<string, HistoryRecord>(StringComparer.Ordinal);
        foreach (var version in versions)
        {
            // Swift builds this with uniqueKeysWithValues; duplicates never reach here
            // because callers suspend pruning when a snapshot reports problems.
            byId[version.Id] = version;
        }
        var keep = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in preserving ?? [])
        {
            var cursor = byId.GetValueOrDefault(id);
            while (cursor is not null && keep.Add(cursor.Id))
            {
                if (cursor.Checkpoint) break;
                cursor = cursor.ParentId is { } parent ? byId.GetValueOrDefault(parent) : null;
            }
        }
        foreach (var item in versions)
        {
            var cursor = item;
            var family = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (cursor is not null && seen.Add(cursor.Id))
            {
                family.Add(cursor.Id);
                if (cursor.Checkpoint)
                {
                    if (retained.Contains(cursor.Id) || item.Kept) keep.UnionWith(family);
                    break;
                }
                cursor = cursor.ParentId is { } parent ? byId.GetValueOrDefault(parent) : null;
            }
        }
        return versions.Where(version => !keep.Contains(version.Id) && !version.Kept).Select(version => version.Path).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary><c>NativeHistory.imageLinks</c>: every link whose value is
    /// also the destination of a Markdown image, in document order.</summary>
    public static List<MoveLink> ImageLinks(string body)
    {
        if (!body.Contains('!', StringComparison.Ordinal))
        {
            return [];
        }
        var links = MoveMarkdown.Links(body);
        var references = links.Where(link => link.Image && link.Kind == MoveLinkKind.Destination).Select(link => link.Value).ToHashSet(StringComparer.Ordinal);
        return links.Where(link => references.Contains(link.Value)).OrderBy(link => link.Start).ToList();
    }

    /// <summary>True when <c>URL(string:)</c> would report a scheme.</summary>
    public static bool HasScheme(string value) => SchemePattern().IsMatch(value);

    /// <summary><c>URL.pathExtension.lowercased()</c> when it is a short
    /// alphanumeric extension, else <c>bin</c>.</summary>
    public static string Extension(string reference)
    {
        var cut = reference.IndexOfAny(['?', '#']);
        var path = cut >= 0 ? reference[..cut] : reference;
        var name = path[(path.LastIndexOf('/') + 1)..];
        name = AppleText.PercentDecode(name) ?? name;
        var dot = name.LastIndexOf('.');
        var extension = dot > 0 ? name[(dot + 1)..].ToLowerInvariant() : string.Empty;
        return ExtensionPattern().IsMatch(extension) ? extension : "bin";
    }

    /// <summary>The ISO 8601 UTC form with milliseconds that
    /// <c>ISO8601DateFormatter</c> (<c>.withFractionalSeconds</c>) and
    /// JavaScript's <c>toISOString</c> write.</summary>
    public static string Timestamp(DateTimeOffset date) =>
        date.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary><c>NativeRevisionIndex.date</c>: internet date-time, with or
    /// without fractional seconds.</summary>
    public static DateTimeOffset? ParseDate(string value)
    {
        var match = DatePattern().Match(value);
        if (!match.Success)
        {
            return null;
        }
        try
        {
            int Part(int group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
            var offset = match.Groups[8].Value is "Z" or "z"
                ? TimeSpan.Zero
                : (match.Groups[8].Value[0] == '-' ? -1 : 1) * new TimeSpan(int.Parse(match.Groups[8].Value.AsSpan(1, 2), CultureInfo.InvariantCulture), int.Parse(match.Groups[8].Value.AsSpan(match.Groups[8].Value.Length - 2, 2), CultureInfo.InvariantCulture), 0);
            var date = new DateTimeOffset(Part(1), Part(2), Part(3), Part(4), Part(5), Part(6), offset);
            var fraction = match.Groups[7].Value;
            if (fraction.Length > 0)
            {
                var digits = fraction.Length > 7 ? fraction[..7] : fraction.PadRight(7, '0');
                date = date.AddTicks(long.Parse(digits, CultureInfo.InvariantCulture));
            }
            return date;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,128}$")]
    private static partial Regex IdentityPattern();

    [GeneratedRegex("^[a-f0-9]{64}$")]
    private static partial Regex HashPattern();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9+.-]*:")]
    private static partial Regex SchemePattern();

    [GeneratedRegex("^[a-z0-9]{1,12}$")]
    private static partial Regex ExtensionPattern();

    [GeneratedRegex(@"^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2}):(\d{2})(?:\.(\d+))?(Z|z|[+-]\d{2}:?\d{2})$")]
    private static partial Regex DatePattern();
}

/// <summary>A history operation that was refused; its message is meant for
/// the user. Nothing was written.</summary>
public sealed class HistoryException(string message) : Exception(message);
