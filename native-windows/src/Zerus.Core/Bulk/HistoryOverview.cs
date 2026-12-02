using Zerus.Core.History;

namespace Zerus.Core.Bulk;

/// <summary>What Settings › Version history shows for a vault
/// (<c>MacHistoryManagementSnapshot</c>): counts, the current retention
/// settings and data preserved because it can't be read.</summary>
public sealed record HistoryOverview(int Versions, int Kept, int Images, HistorySettings Settings, IReadOnlyList<string> Problems);

/// <summary>One version a reviewed history change deletes.</summary>
public sealed record HistoryRemoval(string Path, string Title, string? Label, string? Timestamp, bool Kept);

/// <summary>Read-only views over <see cref="HistoryMaintenance"/> for the
/// Version history settings pane.</summary>
public static class HistoryManagement
{
    public static HistoryOverview Overview(string root)
    {
        var snapshot = HistoryMaintenance.TakeSnapshot(root);
        var versions = snapshot.Groups.SelectMany(group => group.Versions).ToList();
        return new HistoryOverview(
            snapshot.Inventory.Records.Count,
            versions.Count(version => version.Kept),
            snapshot.Inventory.Blobs.Count,
            new HistorySettings(snapshot.Configuration.Enabled, snapshot.Configuration.Limit),
            snapshot.Problems.ToList());
    }

    /// <summary>The removed versions with their note title, label and time.</summary>
    public static IReadOnlyList<HistoryRemoval> Removals(HistoryMaintenancePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.RemovedRecords.Select(path =>
        {
            var group = plan.Snapshot.Groups.FirstOrDefault(group => path.StartsWith(".zerus/history/notes/" + group.Id + "/", StringComparison.Ordinal));
            var version = group?.Versions.FirstOrDefault(version => version.Path == path);
            return new HistoryRemoval(path, group?.Title ?? "Unrecognized history", version is null ? null : version.Label ?? "Saved version", version?.Timestamp, version?.Kept == true);
        }).ToList();
    }

    /// <summary>True when the note has automatic history to clear.</summary>
    public static bool HasNoteHistory(string root, string notePath)
    {
        try
        {
            var text = HistoryFiles.Decode(HistoryFiles.Read(root, notePath) ?? []);
            return text is not null && new AppleNote(notePath, text).StableId is { } id && HistoryText.Identity(id)
                && Directory.Exists(Path.Combine(root, ".zerus", "history", "notes", id));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HistoryException)
        {
            return false;
        }
    }
}
