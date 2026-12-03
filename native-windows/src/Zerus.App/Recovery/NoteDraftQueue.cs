using Zerus.Core.Recovery;

namespace Zerus.App.Recovery;

/// <summary>
/// The app's note recovery drafts (<c>MacNoteRecoveryStore</c>) in the
/// device folder's <c>Drafts</c> (never inside a vault). Checkpoints are
/// written off the UI thread in edit order, keeping only the newest queued
/// text per note; removals and reads wait for earlier writes.
/// </summary>
internal static class NoteDraftQueue
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Request> Pending = new(StringComparer.Ordinal);
    private static Task _chain = Task.CompletedTask;
    private static NoteDrafts? _store;

    private sealed class Request(string root, string path, string baseline, string body)
    {
        public string Root = root, Path = path, Baseline = baseline, Body = body;
    }

    /// <summary>This app process's owner id for the drafts it writes.</summary>
    public static string WindowId { get; } = Guid.NewGuid().ToString().ToUpperInvariant();

    /// <summary>The store, or null when there is no device folder (UI tests without one).</summary>
    public static NoteDrafts? Store
    {
        get
        {
            if (Models.DeviceStore.PathFor("Drafts") is not { } folder) return null;
            lock (Gate)
            {
                if (_store is null || !string.Equals(_store.Directory, Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase)) _store = new NoteDrafts(folder);
                return _store;
            }
        }
    }

    /// <summary>A move guard: true when the note has a retained draft (or the
    /// drafts folder can't be read, so moves fail closed).</summary>
    public static Func<string, bool>? Guard(string root)
    {
        if (Store is not { } store) return null;
        return path =>
        {
            Flush();
            try
            {
                return store.HasRetained(root, path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return true;
            }
        };
    }

    public static void Checkpoint(string root, string path, string baseline, string body)
    {
        if (Store is not { } store) return;
        var key = root + "\n" + path;
        lock (Gate)
        {
            if (Pending.TryGetValue(key, out var queued))
            {
                queued.Baseline = baseline;
                queued.Body = body;
                return;
            }
            Pending[key] = new Request(root, path, baseline, body);
            Chain(() =>
            {
                Request request;
                lock (Gate)
                {
                    if (!Pending.Remove(key, out request!)) return;
                }
                store.Checkpoint(request.Root, request.Path, request.Baseline, request.Body, WindowId);
            });
        }
    }

    public static void Remove(string root, string path, IReadOnlyList<NoteDraftRecord>? adopted = null)
    {
        if (Store is not { } store) return;
        lock (Gate)
        {
            Pending.Remove(root + "\n" + path);
            Chain(() => store.Remove(root, path, WindowId, adopted));
        }
    }

    /// <summary>Keeps the note's current draft for review under a new owner.</summary>
    public static void Retire(string root, string path)
    {
        if (Store is not { } store) return;
        lock (Gate)
        {
            Chain(() => store.Retire(root, path, WindowId));
        }
    }

    /// <summary>Waits for queued checkpoints and removals.</summary>
    public static void Flush()
    {
        Task chain;
        lock (Gate)
        {
            chain = _chain;
        }
        chain.Wait();
    }

    public static Task FlushAsync()
    {
        lock (Gate)
        {
            return _chain;
        }
    }

    private static void Chain(Action work) =>
        _chain = _chain.ContinueWith(_ =>
        {
            try
            {
                work();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                App.Log(error);
            }
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
}
