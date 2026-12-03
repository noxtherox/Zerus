using Zerus.App.Recovery;

namespace Zerus.App;

/// <summary>
/// Recovery-draft owners per window (<c>MacWorkspace.draftOwner</c> and
/// <c>liveDraftOwners</c>): each main window writes its note drafts under its
/// own id. Opening a note resumes only drafts whose owner is not another live
/// window on the same vault, and a save removes adopted drafts only when
/// their owner is not live, so window B never adopts or deletes a draft that
/// live window A still owns.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>This window's owner id for the drafts its notes write.</summary>
    internal string DraftOwner { get; } = NoteDraftQueue.NewOwner();

    /// <summary>The draft owners of the other live windows on <paramref name="root"/>.</summary>
    internal static HashSet<string> LiveDraftOwners(string root, string except) =>
        App.OpenWindows.OfType<MainWindow>()
            .Where(window => window.DraftOwner != except && window._library is { } library && SameVault(library.Root, root))
            .Select(window => window.DraftOwner)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>The draft owner of the main window that hosts <paramref name="xamlRoot"/>
    /// (Files and Links note panes), or the shared fallback.</summary>
    internal static string DraftOwnerFor(Microsoft.UI.Xaml.XamlRoot? xamlRoot) =>
        App.OpenWindows.OfType<MainWindow>().FirstOrDefault(window => xamlRoot is not null && ReferenceEquals(window.Content?.XamlRoot, xamlRoot))?.DraftOwner
        ?? NoteDraftQueue.WindowId;
}
