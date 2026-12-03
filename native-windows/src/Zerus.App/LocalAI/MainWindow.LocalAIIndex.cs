using System.Runtime.CompilerServices;
using Microsoft.UI.Dispatching;
using Zerus.App.LocalAI;
using Zerus.App.Models;
using Zerus.Core.LocalAI;

namespace Zerus.App;

/// <summary>
/// Keeps the open vault's semantic index current (macOS MacLocalAIIndexing:
/// re-synced a few seconds after the notes change, the vault changes or the
/// model becomes ready), and feeds Ask from it.
/// </summary>
public sealed partial class MainWindow
{
    private DispatcherQueueTimer? _localAIIndexTimer;
    private (string Root, int Count, int Signature)? _localAIIndexed;

    /// <summary>Starts the periodic check (called once the window is set up).</summary>
    private void StartLocalAIIndexing()
    {
        _localAIIndexTimer = DispatcherQueue.CreateTimer();
        _localAIIndexTimer.Interval = TimeSpan.FromSeconds(3);
        _localAIIndexTimer.Tick += (_, _) => CheckLocalAIIndex();
        _localAIIndexTimer.Start();
        Closed += (_, _) => _localAIIndexTimer?.Stop();
    }

    private void CheckLocalAIIndex()
    {
        if (_library is not { } library || !OnDeviceAI.CanGenerateCached) return;
        // Notes are replaced (new objects) whenever they change, so identities make a cheap signature.
        var signature = 17;
        var all = library.All;
        foreach (var note in all) signature = unchecked((signature * 31) + RuntimeHelpers.GetHashCode(note));
        var current = (library.Root, all.Count, signature);
        if (_localAIIndexed == current) return;
        _localAIIndexed = current;
        LocalAIIndexing.Sync(library.Root, LocalAINotes(library));
    }

    /// <summary>The vault's notes as the local AI sees them (Trash left out).</summary>
    internal static List<LocalAINote> LocalAINotes(VaultLibrary library) =>
        library.All.Where(note => !note.Path.StartsWith(".trash/", StringComparison.Ordinal)).Select(note => new LocalAINote(note.Path, note.Content)).ToList();

    /// <summary>Ask's sources: the vault index (embeddings once complete,
    /// BM25 before), else the keyword fallback.</summary>
    private async Task<List<LocalAIAskSource>> AskSourcesAsync(VaultLibrary library, string question, CancellationToken cancellation)
    {
        var notes = LocalAINotes(library);
        var sources = await Task.Run(() => LocalAIIndexing.AskSourcesAsync(library.Root, notes, question, cancellation: cancellation), cancellation);
        return sources.Count > 0 ? sources : AskSources(library, question);
    }
}
