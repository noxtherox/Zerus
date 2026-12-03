using Zerus.App.Editor;
using Zerus.Core;

namespace Zerus.App;

/// <summary>
/// Unsaved editor text kept in a recovery copy (native-ios VaultStore
/// <c>showRecovery</c>: the dirty sessions of the vault being recovered,
/// sorted by path). Every window's open note and kept tab sessions count.
/// </summary>
public sealed partial class MainWindow
{
    private IEnumerable<NoteSession> OpenSessions()
    {
        if (_session is { } session) yield return session;
        foreach (var kept in _tabSessions.Values) yield return kept.Session;
    }

    /// <summary>The unsaved notes of <paramref name="root"/> open in any window.</summary>
    internal static List<VaultRecoveryDraft> UnsavedRecoveryDrafts(string root)
    {
        var canonical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var drafts = new Dictionary<string, VaultRecoveryDraft>(StringComparer.Ordinal);
        foreach (var window in App.OpenWindows.OfType<MainWindow>())
        {
            foreach (var session in window.OpenSessions())
            {
                if (session.IsExternal || !session.HasUnsavedChanges) continue;
                if (!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(session.Root)), canonical, StringComparison.OrdinalIgnoreCase)) continue;
                drafts.TryAdd(session.RelativePath, new VaultRecoveryDraft(session.RelativePath, System.Text.Encoding.UTF8.GetBytes(session.Document.Serialize())));
            }
        }
        return drafts.Values.OrderBy(draft => draft.Path, StringComparer.Ordinal).ToList();
    }
}
