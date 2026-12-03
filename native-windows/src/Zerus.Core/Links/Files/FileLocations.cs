using System.Globalization;
using System.Text;

namespace Zerus.Core.Links.Files;

/// <summary>A shared file location (<c>.zerus/file-locations.json</c>).</summary>
public sealed record FileLocation(string Id, string Name);

/// <summary>A change to the shared file locations (<c>NativeFileLocationChange</c>).</summary>
public abstract record FileLocationChange
{
    private FileLocationChange()
    {
    }

    /// <summary>Adds a location; the Mac uses a new lowercase UUID as its id.</summary>
    public sealed record Add(string Id, string Name) : FileLocationChange;

    public sealed record Rename(FileLocation Location, string Name) : FileLocationChange;

    /// <summary>Removes a location no note (Trash included) still uses.</summary>
    public sealed record Remove(FileLocation Location) : FileLocationChange;
}

/// <summary>
/// <c>NativeFileLocations</c>: the vault's named file locations. Every
/// device maps each location to a folder of its own (<see cref="FileMappings"/>),
/// so a note's <c>location</c> reference resolves on all of them. Foreign
/// top-level fields and unreadable records are preserved on writes.
/// </summary>
public sealed class FileLocations
{
    public const string RelativePath = ".zerus/file-locations.json";

    private FileLocations(byte[]? bytes, List<FileLocation> locations, string? warning)
    {
        Bytes = bytes;
        Locations = locations;
        Warning = warning;
    }

    /// <summary>The file's bytes when read (null when it does not exist).</summary>
    public byte[]? Bytes { get; }

    public IReadOnlyList<FileLocation> Locations { get; }

    /// <summary>Set when some records were unreadable (they are kept).</summary>
    public string? Warning { get; }

    public static FileLocations Read(string root) => Parse(LinkFiles.Read(root, RelativePath));

    internal static FileLocations Parse(byte[]? bytes)
    {
        if (bytes is null)
        {
            return new FileLocations(null, [], null);
        }
        var records = Records(Object(bytes));
        var known = new List<FileLocation>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in records)
        {
            if (record is Dictionary<string, object?> raw && raw.GetValueOrDefault("id") is string { Length: > 0 } id
                && raw.GetValueOrDefault("name") is string name && AppleText.TrimWhitespaceAndNewlines(name).Length > 0 && seen.Add(id))
            {
                known.Add(new FileLocation(id, name));
            }
        }
        return new FileLocations(bytes, known, records.Count == known.Count ? null : "Some file-location records are unsupported and have been preserved.");
    }

    private static Dictionary<string, object?> Object(byte[] bytes)
    {
        var unsupported = new NoteOperationException("File locations use an unsupported format. The original file is preserved.");
        try
        {
            if (AppleJson.Parse(bytes) is Dictionary<string, object?> value && History.HistoryText.Integer(value.GetValueOrDefault("version")) == 1
                && value.GetValueOrDefault("locations") is List<object?>)
            {
                return value;
            }
        }
        catch (System.Text.Json.JsonException)
        {
        }
        throw unsupported;
    }

    private static List<object?> Records(Dictionary<string, object?> value) => (List<object?>)value["locations"]!;

    /// <summary>
    /// <c>changeFileLocation</c>: adds, renames or removes a location in one
    /// transaction (removal also checks that no note, Trash included, still
    /// names it). Written like Foundation (pretty-printed, sorted keys).
    /// Refuses with <see cref="NoteOperationException"/> when the record
    /// changed since <paramref name="current"/> was read.
    /// </summary>
    public static FileLocations Change(string root, FileLocationChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var current = Read(root);
        var value = current.Bytes is null
            ? new Dictionary<string, object?>(StringComparer.Ordinal) { ["version"] = new AppleJsonNumber("1"), ["locations"] = new List<object?>() }
            : Object(current.Bytes);
        var records = Records(value);
        var (id, name) = change switch
        {
            FileLocationChange.Add add => (add.Id, add.Name),
            FileLocationChange.Rename rename => (rename.Location.Id, rename.Name),
            FileLocationChange.Remove remove => (remove.Location.Id, (string?)null),
            _ => throw new ArgumentException("Unknown change.", nameof(change)),
        };
        if (name is not null)
        {
            var trimmed = AppleText.TrimWhitespaceAndNewlines(name);
            if (trimmed.Length == 0 || new StringInfo(name).LengthInTextElements > 200 || name.Any(c => (int)c is 0x0A or 0x0B or 0x0C or 0x0D or 0x85 or 0x2028 or 0x2029))
            {
                throw new NoteOperationException("Use a location name of 1–200 characters on one line.");
            }
            name = trimmed;
        }
        var matches = Enumerable.Range(0, records.Count).Where(index => records[index] is Dictionary<string, object?> record && record.GetValueOrDefault("id") as string == id).ToList();
        var dependencies = new List<FileChange>();
        SortedSet<string>? inventory = null;
        switch (change)
        {
            case FileLocationChange.Add:
                if (id.Length == 0 || matches.Count > 0)
                {
                    throw new NoteOperationException("That file location already exists.");
                }
                records.Add(new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = id, ["name"] = name });
                break;
            case FileLocationChange.Rename { Location: var original }:
                Matching(records, matches, original)["name"] = name;
                break;
            case FileLocationChange.Remove { Location: var original }:
                Matching(records, matches, original);
                var notes = LinkFiles.Scan(root);
                inventory = LinkFiles.Inventory(root);
                if (notes.Any(note => note.Frontmatter.Entries.Any(entry => entry.Key.Equals("zerus-file-location", StringComparison.OrdinalIgnoreCase) && (entry.Value is null || entry.Value.Display == id))))
                {
                    throw new NoteOperationException("Notes still use this location, including any in Recently Deleted. Replace or detach those connections before removing it.");
                }
                dependencies = LinkFiles.Reads(notes);
                records.RemoveAt(matches[0]);
                break;
        }
        string json;
        try
        {
            json = AppleJson.Write(value, pretty: true, emptyContainers: true, fractions: false);
        }
        catch (AppleJsonUnsupportedException)
        {
            throw new NoteOperationException("File locations contain values Zerus on Windows can’t rewrite exactly. Use Zerus on Mac or iPhone for this change for now.");
        }
        var after = Encoding.UTF8.GetBytes(json);
        dependencies.Add(new FileChange(RelativePath, current.Bytes, after));
        VaultTransaction.Apply(root, dependencies, () =>
        {
            if (inventory is not null && !LinkFiles.Inventory(root).SetEquals(inventory))
            {
                throw new NoteOperationException("Notes changed while removing the location. Refresh and try again.");
            }
        });
        return Parse(after);
    }

    private static Dictionary<string, object?> Matching(List<object?> records, List<int> matches, FileLocation original)
    {
        if (matches.Count != 1 || records[matches[0]] is not Dictionary<string, object?> record || record.GetValueOrDefault("name") as string != original.Name)
        {
            throw new NoteOperationException("This file location changed. Refresh before editing it.");
        }
        return record;
    }
}
