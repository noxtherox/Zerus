using System.Globalization;
using System.Text;
using Zerus.Core;

namespace Zerus.App.Models;

/// <summary>A note row in the list. Partial so CsWinRT can marshal it under Native AOT.</summary>
public sealed partial class NoteItem(ScannedNote note) : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public ScannedNote Note { get; private set; } = note;
    public string Title => Note.Title;
    public string Excerpt { get; private set; } = BuildExcerpt(note);

    /// <summary>Shows a saved revision of the same note without rebuilding the list.</summary>
    public void Update(ScannedNote note)
    {
        Note = note;
        Excerpt = BuildExcerpt(note);
        foreach (var name in new[] { nameof(Title), nameof(Excerpt), nameof(ExcerptVisibility), nameof(Meta) })
        {
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
        }
    }
    public Microsoft.UI.Xaml.Visibility ExcerptVisibility =>
        Excerpt.Length == 0 ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
    public string Folder => Note.Folder.Length == 0 ? "Vault root" : Note.Folder;
    public string Updated => FormatRelative(DateTimeOffset.FromUnixTimeMilliseconds(Note.UpdatedAtMs).ToLocalTime());
    public string Meta => $"{Folder} · {Updated}";

    private static string BuildExcerpt(ScannedNote note)
    {
        var titleSkipped = false;
        foreach (var raw in Frontmatter.NoteBody(note.Content).Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("```", StringComparison.Ordinal) || line is "---" or "***")
            {
                continue;
            }
            if (!titleSkipped && line.TrimStart('#').Trim() == note.Title)
            {
                titleSkipped = true;
                continue;
            }
            line = line.TrimStart('#', '>', '-', '*', '+', ' ', '\t');
            if (line.StartsWith("[ ] ", StringComparison.Ordinal) || line.StartsWith("[x] ", StringComparison.OrdinalIgnoreCase))
            {
                line = line[4..];
            }
            line = StripInlineMarkup(line);
            if (line.Length == 0)
            {
                continue;
            }
            return line.Length > 160 ? string.Concat(line.AsSpan(0, 160), "…") : line;
        }
        return string.Empty;
    }

    /// <summary>Plain-text preview of a Markdown line: drops emphasis/code
    /// markers and keeps link text. Not a Markdown renderer.</summary>
    internal static string StripInlineMarkup(string line)
    {
        line = line.Replace("**", "", StringComparison.Ordinal)
            .Replace("__", "", StringComparison.Ordinal)
            .Replace("~~", "", StringComparison.Ordinal)
            .Replace("`", "", StringComparison.Ordinal);
        line = WikiLink().Replace(line, match => match.Groups[2].Success ? match.Groups[2].Value : match.Groups[1].Value);
        return MarkdownLink().Replace(line, "$1").Trim();
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\[\[([^\]|]+)(?:\|([^\]]+))?\]\]")]
    private static partial System.Text.RegularExpressions.Regex WikiLink();

    [System.Text.RegularExpressions.GeneratedRegex(@"!?\[([^\]]*)\]\([^)]*\)")]
    private static partial System.Text.RegularExpressions.Regex MarkdownLink();

    internal static string FormatRelative(DateTimeOffset time)
    {
        var today = DateTimeOffset.Now.Date;
        var day = time.Date;
        if (day == today) return time.ToString("t", CultureInfo.CurrentCulture);
        if (day == today.AddDays(-1)) return "Yesterday";
        if (day > today.AddDays(-7)) return time.ToString("dddd", CultureInfo.CurrentCulture);
        return time.ToString("d", CultureInfo.CurrentCulture);
    }
}

/// <summary>A sidebar row: "All notes", "Pinned", or a vault folder.</summary>
public sealed partial class FolderItem(string label, string? path, int depth, int count, string glyph)
{
    public string Label { get; } = label;
    /// <summary>Vault-relative folder; null for the smart collections.</summary>
    public string? Path { get; } = path;
    public bool IsPinnedCollection => Glyph == PinGlyph;
    public int Depth { get; } = depth;
    public string Count { get; } = count.ToString(CultureInfo.CurrentCulture);
    public string Glyph { get; } = glyph;
    public Microsoft.UI.Xaml.Thickness Indent => new(12 + Depth * 16, 0, 0, 0);

    public const string AllGlyph = "";
    public const string PinGlyph = "";
    public const string FolderGlyph = "";
}

/// <summary>An opened vault: the scanned notes plus the derived sidebar tree.</summary>
public sealed class VaultLibrary
{
    private VaultLibrary(string root, List<ScannedNote> notes, IReadOnlyList<string> unreadable)
    {
        Root = root;
        Name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(root));
        Notes = notes
            .Where(note => !note.Archived && !note.Path.StartsWith(".trash/", StringComparison.Ordinal))
            .OrderByDescending(note => note.UpdatedAtMs)
            .ToList();
        Unreadable = unreadable;
        Folders = BuildFolders(Notes);
    }

    public string Root { get; }
    public string Name { get; }
    public List<ScannedNote> Notes { get; }

    /// <summary>Swaps in a note's newly saved revision (same path).</summary>
    public void Replace(ScannedNote note)
    {
        var index = Notes.FindIndex(existing => existing.Path == note.Path);
        if (index >= 0)
        {
            Notes[index] = note;
        }
    }

    /// <summary>Resolves a [[wiki link]] target: a vault-relative path (with or
    /// without ".md"), a file name, or a note title; case-insensitive.</summary>
    public ScannedNote? FindLinkTarget(string target)
    {
        target = target.Split('#')[0].Trim().Replace('\\', '/');
        if (target.Length == 0) return null;
        var withExtension = target.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? target : target + ".md";
        return Notes.FirstOrDefault(note => note.Path.Equals(withExtension, StringComparison.OrdinalIgnoreCase))
            ?? Notes.FirstOrDefault(note => note.Path.EndsWith("/" + withExtension, StringComparison.OrdinalIgnoreCase))
            ?? Notes.FirstOrDefault(note => note.Title.Equals(target, StringComparison.OrdinalIgnoreCase));
    }
    public IReadOnlyList<string> Unreadable { get; }
    public IReadOnlyList<FolderItem> Folders { get; }

    /// <summary>Why the first unreadable note failed, for the status message.</summary>
    public Exception? FirstUnreadableError { get; private init; }

    /// <summary>True when every unreadable note failed UTF-8 decoding (as
    /// opposed to an I/O error such as a cloud file that didn't download).</summary>
    public bool UnreadableAreAllInvalidText { get; private init; }

    /// <summary>Scans on a background thread. Unreadable notes are skipped and
    /// reported. Notes that failed with an I/O error are retried: iCloud and
    /// OneDrive placeholders can fail on first access while they download.</summary>
    public static Task<VaultLibrary> LoadAsync(string root, CancellationToken cancellation = default) =>
        Task.Run(async () =>
        {
            var failures = new List<(string Path, Exception Error)>();
            var notes = Vault.Scan(root, (path, error) => failures.Add((path, error)), cancellation);
            for (var attempt = 0; attempt < 3 && failures.Any(failure => failure.Error is not DecoderFallbackException); attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(1 + attempt), cancellation).ConfigureAwait(false);
                var retry = failures;
                failures = [];
                foreach (var (path, previous) in retry)
                {
                    if (previous is DecoderFallbackException)
                    {
                        failures.Add((path, previous));
                        continue;
                    }
                    try
                    {
                        notes.Add(Vault.ReadNote(root, path));
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or DecoderFallbackException)
                    {
                        failures.Add((path, error));
                    }
                }
            }
            foreach (var (path, error) in failures)
            {
                App.Log(new IOException($"Couldn't read note {path}", error));
            }
            return new VaultLibrary(root, notes, failures.ConvertAll(failure => failure.Path))
            {
                FirstUnreadableError = failures.FirstOrDefault().Error,
                UnreadableAreAllInvalidText = failures.TrueForAll(failure => failure.Error is DecoderFallbackException),
            };
        }, cancellation);

    public IEnumerable<NoteItem> Filter(FolderItem? folder, string query)
    {
        IEnumerable<ScannedNote> notes = Notes;
        if (folder?.IsPinnedCollection == true)
        {
            notes = notes.Where(note => note.Pinned);
        }
        else if (folder?.Path is { } path)
        {
            notes = notes.Where(note => note.Folder == path || note.Folder.StartsWith(path + "/", StringComparison.Ordinal));
        }
        query = query.Trim();
        if (query.Length > 0)
        {
            notes = notes.Where(note =>
                note.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || note.Path.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || note.Content.Contains(query, StringComparison.CurrentCultureIgnoreCase));
        }
        return notes
            .OrderByDescending(note => note.Pinned)
            .ThenByDescending(note => note.UpdatedAtMs)
            .Select(note => new NoteItem(note));
    }

    private static List<FolderItem> BuildFolders(List<ScannedNote> notes)
    {
        var counts = new SortedDictionary<string, int>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var note in notes)
        {
            var folder = note.Folder;
            while (folder.Length > 0)
            {
                counts[folder] = counts.GetValueOrDefault(folder) + 1;
                var slash = folder.LastIndexOf('/');
                folder = slash < 0 ? string.Empty : folder[..slash];
            }
        }
        var items = new List<FolderItem>
        {
            new("All notes", null, 0, notes.Count, FolderItem.AllGlyph),
        };
        var pinned = notes.Count(note => note.Pinned);
        if (pinned > 0)
        {
            items.Add(new FolderItem("Pinned", null, 0, pinned, FolderItem.PinGlyph));
        }
        // Sort by path components so children follow their parent.
        foreach (var (path, count) in counts.OrderBy(entry => entry.Key.Replace('/', '\u0001'), StringComparer.CurrentCultureIgnoreCase))
        {
            var depth = path.Count(character => character == '/');
            var label = path[(path.LastIndexOf('/') + 1)..];
            items.Add(new FolderItem(label, path, depth, count, FolderItem.FolderGlyph));
        }
        return items;
    }
}
