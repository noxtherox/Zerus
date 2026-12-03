using Microsoft.UI.Xaml;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>
/// The outline's current heading (MacRichEditor onVisibleHeading): the last
/// heading at or above 48 px below the top of the editor's viewport, as an
/// index into <see cref="Headings"/> (null above the first heading).
/// Recomputed at most every 80 ms while scrolling and after edits.
/// </summary>
public sealed partial class NoteEditor
{
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _visibleHeadingTimer;
    private int? _visibleHeading;

    /// <summary>Raised with the visible heading's index in <see cref="Headings"/>, or null.</summary>
    public event EventHandler<int?>? VisibleHeadingChanged;

    public int? VisibleHeading => _visibleHeading;

    private void InitializeVisibleHeading()
    {
        _scroller.ViewChanged += (_, _) => ScheduleVisibleHeading();
        _rows.SizeChanged += (_, _) => ScheduleVisibleHeading();
    }

    private void ScheduleVisibleHeading()
    {
        if (VisibleHeadingChanged is null) return;
        if (_visibleHeadingTimer is null)
        {
            _visibleHeadingTimer = DispatcherQueue.CreateTimer();
            _visibleHeadingTimer.Interval = TimeSpan.FromMilliseconds(80);
            _visibleHeadingTimer.IsRepeating = false;
            _visibleHeadingTimer.Tick += (_, _) => UpdateVisibleHeading();
        }
        if (!_visibleHeadingTimer.IsRunning) _visibleHeadingTimer.Start();
    }

    private void UpdateVisibleHeading()
    {
        int? current = null;
        if (_session is not null && _scroller.XamlRoot is not null)
        {
            var count = 0;
            for (var index = 0; index < Blocks.Count && index < _rows.Children.Count; index++)
            {
                if (Blocks[index].Kind != BlockKind.Heading) continue;
                if (RowAt(index) is not { } row) continue;
                var top = row.TransformToVisual(_scroller).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
                if (top > 48) break;
                count++;
            }
            current = count == 0 ? null : count - 1;
        }
        if (current == _visibleHeading) return;
        _visibleHeading = current;
        VisibleHeadingChanged?.Invoke(this, current);
    }
}
