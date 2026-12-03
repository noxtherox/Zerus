using Zerus.Core;

namespace Zerus.App;

/// <summary>
/// MacRecovery <c>checkRecovery</c>: Restore version, New revision, Make
/// current and Move revision to Trash refuse while this note has a retained
/// recovery draft on this PC (in any window), before the review and again
/// before the change is written.
/// </summary>
internal sealed partial class HistoryWindow
{
    private async Task CheckRetainedDraftAsync()
    {
        var path = _notePath;
        if (Recovery.NoteDraftQueue.Guard(_root) is { } retained && await Task.Run(() => retained(path)))
        {
            throw new NoteOperationException("Resolve or export this note’s retained recovery draft before restoring a version.");
        }
    }
}
