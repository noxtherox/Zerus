namespace Zerus.App.Editor;

/// <summary>
/// Builds the rows' faces (BlockRow.EnsureFace): a text box per text block
/// draws its text, so starting to edit swaps nothing. A text box costs about
/// twelve times a displayed text block (time and memory), so the visible rows
/// get theirs first and the others follow one or two at a time, nearest
/// first, between frames. A long note keeps faces only on the rows nearest
/// the viewport; the farthest give theirs up as the view moves.
/// </summary>
public sealed partial class NoteEditor
{
    private bool _facesQueued;

    /// <summary>Time a pass may spend on rows outside the viewport (a face takes about 7 ms).</summary>
    private const int OffscreenBudgetMs = 8;

    /// <summary>Faces kept at most (about 0.4 MB each): some fifteen screens of paragraphs.</summary>
    private const int MaxFaces = 200;

    private void InitializeFaces()
    {
        _scroller.ViewChanged += (_, _) => ScheduleFaces();
        _rows.SizeChanged += (_, _) => ScheduleFaces();
    }

    private void ScheduleFaces()
    {
        if (_facesQueued) return;
        _facesQueued = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, BuildFaces);
    }

    private void BuildFaces()
    {
        _facesQueued = false;
        if (_session is null || _sourceMode || _scroller.XamlRoot is null) return;
        var top = _scroller.VerticalOffset;
        var bottom = top + _scroller.ViewportHeight;
        var waiting = new List<(BlockRow Row, double Distance)>();
        var holding = new List<(BlockRow Row, double Distance)>();
        var offset = _column.Padding.Top;
        foreach (var row in _rows.Children.OfType<BlockRow>())
        {
            var height = row.ActualHeight;
            var distance = offset + height < top ? top - (offset + height) : offset > bottom ? offset - bottom : 0;
            if (row.NeedsFace) waiting.Add((row, distance));
            else if (row.HasFace) holding.Add((row, distance));
            offset += height;
        }
        if (waiting.Count == 0) return;
        // The farthest faces first, to give up for nearer rows.
        holding.Sort((a, b) => b.Distance.CompareTo(a.Distance));
        var spare = holding.Count;
        var released = 0;
        var built = 0;
        var visible = waiting.Any(item => item.Distance == 0);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var (row, distance) in waiting.OrderBy(item => item.Distance))
        {
            // Every visible row at once (they are on screen); the rest one by one
            // within a frame's slack, so typing and scrolling keep the frame rate.
            if (distance > 0 && (visible || built > 0 && clock.ElapsedMilliseconds >= OffscreenBudgetMs)) break;
            if (spare + built >= MaxFaces)
            {
                // Only a face farther away than this row is given up (never one on screen).
                if (released >= holding.Count || holding[released].Distance <= distance) break;
                holding[released++].Row.ReleaseFace();
                spare--;
            }
            if (row.EnsureFace()) built++;
        }
        // Rows not laid out yet come back with the next layout (SizeChanged).
        if (built > 0) ScheduleFaces();
    }
}
