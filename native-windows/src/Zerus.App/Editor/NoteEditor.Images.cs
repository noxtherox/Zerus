using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

public sealed partial class NoteEditor
{
    private readonly ContentControl _accessory = new()
    {
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalContentAlignment = HorizontalAlignment.Right,
        Margin = new Thickness(8, 0, 12, 0),
        IsTabStop = false,
    };

    /// <summary>Controls shown at the end of the formatting toolbar (the
    /// external-file project folder, MacExternalNotesView); null removes them.</summary>
    internal UIElement? ToolbarAccessory
    {
        get => _accessory.Content as UIElement;
        set => _accessory.Content = value;
    }

    /// <summary>Writes a dragged image size (MacMarkdown beginImageResize):
    /// the width in points; the height only when the image already had one.
    /// Ignored when the block changed since the drag began.</summary>
    internal void ResizeImage(BlockRow row, int sourceStart, string originalText, double width, double height)
    {
        if (_session is null || row.Block.Text != originalText || IndexOf(row) < 0) return;
        var literal = ImageMarkup.Find(originalText).FirstOrDefault(found => found.Start == sourceStart);
        if (literal.Image is not { } image) return;
        var resized = image with
        {
            Width = Math.Clamp((int)Math.Round(width), 1, 8192),
            Height = image.Height is null ? null : Math.Clamp((int)Math.Round(height), 1, 8192),
        };
        if (resized.Problem() is { } problem)
        {
            ReportProblem(problem);
            return;
        }
        ReplaceBlockText(row, originalText.Remove(literal.Start, literal.Length).Insert(literal.Start, resized.Markdown));
    }

    private static bool _testHooksRan;

    /// <summary>UI tests (ZERUS_AUTOMATION=1, once per run, on the first note
    /// loaded that has an image or the text): <c>ZERUS_TEST_RESIZE_IMAGE=width</c> resizes its first image as
    /// a drag would; <c>ZERUS_TEST_LINK_PICKER=text</c> selects that text and
    /// chooses the first suggestion of the toolbar's note link picker.</summary>
    private void RunTestHooks()
    {
        if (_testHooksRan || !App.Automation || _session is null) return;
        var resize = Environment.GetEnvironmentVariable("ZERUS_TEST_RESIZE_IMAGE");
        var picker = Environment.GetEnvironmentVariable("ZERUS_TEST_LINK_PICKER");
        var applies = (int.TryParse(resize, out _) && Blocks.Any(block => ImageMarkup.Find(block.Text).Count > 0))
            || (!string.IsNullOrEmpty(picker) && Blocks.Any(block => block.Text.Contains(picker, StringComparison.Ordinal)));
        if (!applies) return;
        _testHooksRan = true;
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(2);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            if (int.TryParse(resize, out var width)) TestResizeFirstImage(width);
            if (!string.IsNullOrEmpty(picker) && _rows.Children.OfType<BlockRow>().FirstOrDefault(row => row.Block.Text.Contains(picker, StringComparison.Ordinal)) is { } target)
            {
                target.BeginEdit(0);
                target.SelectRange(target.Block.Text.IndexOf(picker, StringComparison.Ordinal), picker.Length);
                target.Format("noteLink");
                Completion.Key(Windows.System.VirtualKey.Enter);
            }
        };
        timer.Start();
    }

    /// <summary>Test hook (UI automation only): resizes the first image of the
    /// open note to <paramref name="width"/> points, as a drag would.</summary>
    internal bool TestResizeFirstImage(int width)
    {
        foreach (var row in _rows.Children.OfType<BlockRow>().ToList())
        {
            if (ImageMarkup.Find(row.Block.Text).FirstOrDefault() is { Image: not null } literal)
            {
                ResizeImage(row, literal.Start, row.Block.Text, width, width);
                return true;
            }
        }
        return false;
    }
}
