using Microsoft.UI.Dispatching;

namespace Zerus.App.Models;

/// <summary>
/// Signals (on the UI thread) that files in the vault may have changed
/// outside this window: other apps, iCloud/OneDrive sync, or another device.
/// Events are debounced, and a slow poll covers events the file system drops
/// (buffer overflows, some network and cloud drives). The receiver
/// reconciles the whole vault, so the event details do not matter.
/// </summary>
internal sealed partial class VaultWatcher : IDisposable
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(60);

    /// <summary>Without a live watcher, the Mac's fallback poll (MacVaultWatcher: 8 seconds).</summary>
    private static readonly TimeSpan UnwatchedPoll = TimeSpan.FromSeconds(8);

    private readonly FileSystemWatcher? _watcher;
    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _debounce;
    private readonly DispatcherQueueTimer _poll;
    private readonly DispatcherQueueTimer _views;

    public VaultWatcher(string root, DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        _debounce = dispatcher.CreateTimer();
        _debounce.Interval = Debounce;
        _debounce.IsRepeating = false;
        _debounce.Tick += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        _views = dispatcher.CreateTimer();
        _views.Interval = Debounce;
        _views.IsRepeating = false;
        _views.Tick += (_, _) => ViewsChanged?.Invoke(this, EventArgs.Empty);
        _poll = dispatcher.CreateTimer();
        _poll.Interval = Poll;
        _poll.IsRepeating = true;
        _poll.Tick += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        _poll.Start();
        try
        {
            _watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = 64 * 1024,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            _watcher.Created += OnEvent;
            _watcher.Changed += OnEvent;
            _watcher.Deleted += OnEvent;
            _watcher.Renamed += OnEvent;
            _watcher.Error += (_, _) => Signal();
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Some drives cannot be watched; the poll still notices changes.
            App.Log(error);
            _watcher?.Dispose();
            _watcher = null;
            _poll.Interval = UnwatchedPoll;
        }
    }

    /// <summary>Raised on the UI thread, at most every 500 ms while events arrive.</summary>
    public event EventHandler? Changed;

    /// <summary>Raised on the UI thread when the shared collection views
    /// (<c>.zerus/views.json</c>, <c>saved-views.json</c>) changed on disk.</summary>
    public event EventHandler? ViewsChanged;

    /// <summary>Requests a check soon, e.g. when the window is activated.</summary>
    public void Signal() => _dispatcher.TryEnqueue(() =>
    {
        _debounce.Stop();
        _debounce.Start();
    });

    private void OnEvent(object sender, FileSystemEventArgs e)
    {
        // App metadata and our own atomic-write temporaries are not notes.
        var name = e.Name ?? string.Empty;
        if (IsSharedView(name) || (e is RenamedEventArgs renamed && IsSharedView(renamed.OldName ?? string.Empty)))
        {
            _dispatcher.TryEnqueue(() =>
            {
                _views.Stop();
                _views.Start();
            });
            return;
        }
        // Folder icons are shared settings the sidebar shows (MacWorkspace.adoptFolderIcons).
        if (IsFolderIcons(name) || (e is RenamedEventArgs moved && IsFolderIcons(moved.OldName ?? string.Empty)))
        {
            Signal();
            return;
        }
        if ((name.StartsWith(".zerus", StringComparison.OrdinalIgnoreCase) && !IsManagedNote(name) && !(e is RenamedEventArgs from && IsManagedNote(from.OldName ?? string.Empty)))
            || Path.GetFileName(name).StartsWith(".zerus-write-", StringComparison.Ordinal))
        {
            return;
        }
        Signal();
    }

    /// <summary>Saved links and file notes (<c>.zerus/links</c>, <c>.zerus/files</c>) are listed in Links and Files.</summary>
    private static bool IsManagedNote(string name)
    {
        var path = name.Replace('/', '\\');
        return (path.StartsWith(@".zerus\links\", StringComparison.OrdinalIgnoreCase) || path.StartsWith(@".zerus\files\", StringComparison.OrdinalIgnoreCase))
            && path.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsFolderIcons(string name) =>
        name.Replace('/', '\\').Equals(@".zerus\type-icons.json", StringComparison.OrdinalIgnoreCase);

    private static bool IsSharedView(string name) =>
        name.Replace('/', '\\').ToLowerInvariant() is ".zerus\\views.json" or ".zerus\\saved-views.json";

    public void Dispose()
    {
        _views.Stop();
        _debounce.Stop();
        _poll.Stop();
        _watcher?.Dispose();
    }
}
