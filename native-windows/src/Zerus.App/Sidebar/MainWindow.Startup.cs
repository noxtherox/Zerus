using Microsoft.UI.Xaml.Controls;
using Zerus.App.Models;
using Zerus.Core;

namespace Zerus.App;

/// <summary>
/// Warm startup (macOS <c>MacStartupCache</c>): a vault opens from this PC's
/// cached scan, then <see cref="Vault.Reconcile"/> re-reads only notes whose
/// modification time changed and drops removed ones. The cache is written
/// after every full load or reconcile and when the window closes.
/// </summary>
public sealed partial class MainWindow
{
    private const string CachedTitle = "Showing cached notes";

    private static async Task<VaultLibrary?> LoadCachedLibraryAsync(string root)
    {
        if (Environment.GetEnvironmentVariable("ZERUS_NO_STARTUP_CACHE") == "1") return null;
        var cached = await Task.Run(() => StartupCache.Load(root));
        return cached is { } value ? VaultLibrary.Cached(root, value.Notes, value.Folders) : null;
    }

    /// <summary>After a vault is shown: reconcile a cached library, or store a fresh scan.</summary>
    private void StartupLoaded(VaultLibrary library)
    {
        if (library.FromCache)
        {
            ShowStatus(InfoBarSeverity.Informational, CachedTitle, "Checking the vault for changes…");
            _ = ReconcileWarmStartAsync(library);
        }
        else
        {
            StoreStartupCache(library);
        }
    }

    private async Task ReconcileWarmStartAsync(VaultLibrary library)
    {
        try
        {
            await Task.Run(library.RefreshFolders);
            if (!ReferenceEquals(library, _library)) return;
            var changes = await Task.Run(() => Vault.Reconcile(library.Root, library.Snapshot()));
            if (!ReferenceEquals(library, _library)) return;
            foreach (var (path, error) in changes.Unreadable)
            {
                App.Log(new IOException($"Couldn't read note {path}", error));
            }
            library.FromCache = false;
            if (!changes.IsEmpty)
            {
                await ApplyOutsideChangesAsync(library, changes);
            }
            else
            {
                RefreshSidebar(selectKey: null);
            }
            if (Status.IsOpen && Status.Title == CachedTitle)
            {
                Status.IsOpen = false;
            }
            StoreStartupCache(library);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or VaultException)
        {
            App.Log(error);
            if (ReferenceEquals(library, _library))
            {
                ShowStatus(InfoBarSeverity.Warning, CachedTitle, "The vault couldn't be checked: " + error.Message + " Changes are still saved normally.");
            }
        }
    }

    private static void StoreStartupCache(VaultLibrary library)
    {
        var notes = library.All.ToList();
        var folders = library.DiskFolders.ToList();
        _ = Task.Run(() => StartupCache.Store(library.Root, notes, folders));
    }

    /// <summary>Saves the latest scan when the window closes (skipped while
    /// a cached library has not been checked yet).</summary>
    private void StoreStartupCacheOnClose()
    {
        if (_library is { FromCache: false } library)
        {
            StartupCache.Store(library.Root, library.All.ToList(), library.DiskFolders.ToList());
        }
    }
}
