using System.Text;

namespace Zerus.Core.History;

/// <summary>
/// This PC's recovery drafts in history cleanup (<c>MacHistoryDrafts</c>,
/// <c>prepareMacHistoryManagement</c>): note, external note and task drafts
/// live outside the vault, so the shared plan cannot see them. Every draft
/// file is captured for the review; a history image whose file name appears
/// in a draft stays, an unreadable draft protects every image, and the
/// review is refused when the drafts change before it is applied.
/// </summary>
public static partial class HistoryMaintenance
{
    private static readonly AsyncLocal<Func<IEnumerable<string>>?> TestDraftFolders = new();

    /// <summary>This PC's recovery draft folders (the app sets note, external
    /// note and task draft folders at startup). Every history snapshot —
    /// reviewed cleanups and automatic retention during saves — reads their
    /// <c>.json</c> files as image references (<c>historyRecoveryDrafts</c>).</summary>
    public static Func<IEnumerable<string>>? DraftFolders { get; set; }

    /// <summary>Tests: draft folders for the current async flow only.</summary>
    internal static IDisposable UseDraftFoldersForTest(params string[] folders)
    {
        var previous = TestDraftFolders.Value;
        TestDraftFolders.Value = () => folders;
        return new Restore(() => TestDraftFolders.Value = previous);
    }

    private sealed class Restore(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    /// <summary>The configured draft folders' files; a linked folder or file
    /// throws (no history files are removed).</summary>
    internal static IReadOnlyDictionary<string, byte[]> LocalRecoveryDrafts() =>
        (TestDraftFolders.Value ?? DraftFolders) is { } folders ? CaptureDrafts(folders()) : new Dictionary<string, byte[]>();

    /// <summary>Every <c>.json</c> file under <paramref name="folders"/>
    /// (recursively), keyed by full path. Missing folders are skipped; a
    /// linked folder or file refuses cleanup, as on the Mac.</summary>
    public static IReadOnlyDictionary<string, byte[]> CaptureDrafts(IEnumerable<string> folders)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>(folders.Select(Path.GetFullPath));
        while (pending.TryPop(out var directory))
        {
            var folder = new DirectoryInfo(directory);
            if (!folder.Exists) continue;
            if (folder.LinkTarget is not null)
            {
                throw new HistoryException("A linked recovery folder prevents history cleanup. Its saved data is preserved.");
            }
            foreach (var child in folder.EnumerateFileSystemInfos())
            {
                if (child.LinkTarget is not null)
                {
                    throw new HistoryException("A linked recovery file prevents history cleanup. Its saved data is preserved.");
                }
                if (child is DirectoryInfo) pending.Push(child.FullName);
                else if (string.Equals(child.Extension, ".json", StringComparison.OrdinalIgnoreCase)) result[child.FullName] = File.ReadAllBytes(child.FullName);
            }
        }
        return result;
    }

    /// <summary>True when both captures hold the same files and bytes.</summary>
    public static bool SameDrafts(IReadOnlyDictionary<string, byte[]> left, IReadOnlyDictionary<string, byte[]> right) =>
        left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out var bytes) && bytes.AsSpan().SequenceEqual(pair.Value));

    /// <summary>The plan without the image files that <paramref name="drafts"/>
    /// still name, with the Mac's warnings. Settings changes collect images
    /// only when they remove versions. Snapshots already count drafts as
    /// references; this keeps the Mac's warnings and covers drafts captured by the app.</summary>
    public static HistoryMaintenancePlan ProtectDrafts(HistoryMaintenancePlan plan, IReadOnlyDictionary<string, byte[]> drafts)
    {
        var strict = new UTF8Encoding(false, true);
        var strings = new List<string>();
        foreach (var bytes in drafts.Values)
        {
            try
            {
                strings.Add(strict.GetString(bytes));
            }
            catch (DecoderFallbackException)
            {
            }
        }
        var opaque = strings.Count != drafts.Count;
        var collects = plan.Kind != HistoryMaintenanceKind.Settings || plan.RemovedRecords.Count > 0;
        // Like the Mac, every history image a draft names counts, removed or not.
        var protectedBlobs = (collects ? plan.Snapshot.Inventory.Blobs : [])
            .Where(path => opaque || strings.Any(text => text.Contains(path[(path.LastIndexOf('/') + 1)..], StringComparison.Ordinal)))
            .ToHashSet(StringComparer.Ordinal);
        if (protectedBlobs.Count == 0 && !opaque) return plan;
        var warnings = plan.Warnings.ToList();
        if (protectedBlobs.Count > 0)
        {
            warnings.Add(protectedBlobs.Count + " history image " + (protectedBlobs.Count == 1 ? "file remains" : "files remain") + " protected by recovery drafts on this PC.");
        }
        if (opaque) warnings.Add("An unreadable recovery draft on this PC keeps all history images protected.");
        return new HistoryMaintenancePlan
        {
            Kind = plan.Kind,
            RemovedRecords = plan.RemovedRecords,
            RemovedBlobs = plan.RemovedBlobs.Where(path => !protectedBlobs.Contains(path)).ToList(),
            Warnings = warnings,
            Settings = plan.Settings,
            Snapshot = plan.Snapshot,
            Changes = plan.Changes.Where(change => !protectedBlobs.Contains(change.Path)).ToList(),
        };
    }
}
