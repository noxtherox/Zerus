using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zerus.App.Models;

namespace Zerus.App;

/// <summary>
/// Interface zoom and interface text size (macOS <c>MacInterfaceZoom</c> and
/// <c>MacInterfaceText</c>), per device.
/// <para>
/// Zoom scales a window's content with a render transform while sizing it to
/// the unscaled space, so layout, hit-testing and scrolling stay consistent.
/// The drawn title bar of the main window is left at 100 % so its drag
/// region and caption buttons keep matching Windows' own (macOS likewise
/// keeps the toolbar outside the zoomed canvas). Flyouts, menus and dialogs
/// open in their own layer and are not zoomed.
/// </para>
/// <para>
/// Text size overrides the application's font-size resources and text
/// styles, so controls, lists and captions grow while their padding stays.
/// Note text keeps its own size (Settings › Editor › Note size). Changes
/// apply live to the main and Settings windows and to auxiliary windows
/// registered with <see cref="Track"/>.
/// </para>
/// </summary>
internal static class InterfaceScale
{
    private static readonly (string Key, double Size)[] FontSizes =
    [
        ("ControlContentThemeFontSize", 14),
        ("ContentControlFontSize", 14),
        ("ToolTipContentThemeFontSize", 12),
        ("TabViewItemHeaderFontSize", 14),
        ("ListViewHeaderItemThemeFontSize", 14),
        ("CaptionTextBlockFontSize", 12),
        ("BodyTextBlockFontSize", 14),
        ("BodyStrongTextBlockFontSize", 14),
        ("SubtitleTextBlockFontSize", 20),
        ("TitleTextBlockFontSize", 28),
    ];

    private static readonly (string Key, double Size)[] TextStyles =
    [
        ("CaptionTextBlockStyle", 12),
        ("BodyTextBlockStyle", 14),
        ("BodyStrongTextBlockStyle", 14),
        ("SubtitleTextBlockStyle", 20),
        ("TitleTextBlockStyle", 28),
    ];

    private static readonly Dictionary<string, Style> OriginalStyles = [];
    private static double _appliedText = 1;

    /// <summary>Every text style instance handed out (original or scaled),
    /// so elements created with an older one can be found and updated.</summary>
    private static readonly Dictionary<Style, string> KnownStyles = new(ReferenceEqualityComparer.Instance);

    /// <summary>Window contents that follow text size changes live.</summary>
    private static readonly List<(WeakReference<FrameworkElement> Root, bool Retheme)> Roots = [];

    /// <summary>Applies the text size to the application resources, then
    /// updates open windows live: text that took a style from code gets the
    /// new style, and control font sizes are re-read from theme resources
    /// (the main window re-toggles its theme in ApplyPalette; other tracked
    /// windows are re-toggled here).</summary>
    public static void ApplyText()
    {
        try
        {
            ApplyTextCore();
        }
        catch (Exception error)
        {
            App.Log(error);
        }
    }

    private static void ApplyTextCore()
    {
        var factor = AppSettings.Current.TextFactor;
        if (factor == _appliedText) return;
        var resources = Application.Current.Resources;
        foreach (var (key, size) in TextStyles)
        {
            if (!OriginalStyles.ContainsKey(key) && resources.TryGetValue(key, out var value) && value is Style style)
            {
                OriginalStyles[key] = style;
                KnownStyles[style] = key;
            }
        }
        foreach (var (key, size) in FontSizes)
        {
            if (factor != 1)
            {
                resources[key] = size * factor;
            }
            else if (resources.ContainsKey(key))
            {
                try
                {
                    resources.Remove(key);
                }
                catch (Exception error) when (error is ArgumentException or KeyNotFoundException or System.Runtime.InteropServices.COMException)
                {
                    resources[key] = size;
                }
            }
        }
        foreach (var (key, size) in TextStyles)
        {
            if (!OriginalStyles.TryGetValue(key, out var original)) continue;
            if (factor == 1)
            {
                resources[key] = original;
                continue;
            }
            var scaled = new Style(typeof(TextBlock)) { BasedOn = original };
            scaled.Setters.Add(new Setter(TextBlock.FontSizeProperty, size * factor));
            resources[key] = scaled;
            KnownStyles[scaled] = key;
        }
        _appliedText = factor;
        RefreshRoots();
    }

    /// <summary>Follows text size changes live in a window that has no zoom
    /// host (auxiliary windows); stops when it closes.</summary>
    public static void Track(Window window)
    {
        if (window.Content is not FrameworkElement root) return;
        var entry = (new WeakReference<FrameworkElement>(root), true);
        Roots.Add(entry);
        window.Closed += (_, _) => Roots.Remove(entry);
    }

    private static void RefreshRoots()
    {
        Roots.RemoveAll(entry => !entry.Root.TryGetTarget(out _));
        foreach (var (reference, retheme) in Roots.ToList())
        {
            if (!reference.TryGetTarget(out var root)) continue;
            try
            {
                Restyle(root, Application.Current.Resources);
                if (retheme)
                {
                    // Theme resources (control font sizes) are re-read on a theme change.
                    var requested = root.RequestedTheme;
                    root.RequestedTheme = root.ActualTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
                    root.RequestedTheme = requested;
                }
            }
            catch (Exception error)
            {
                App.Log(error);
            }
        }
    }

    private static void Restyle(DependencyObject element, ResourceDictionary resources)
    {
        if (element is TextBlock { Style: { } style } text
            && KnownStyles.TryGetValue(style, out var key)
            && resources.TryGetValue(key, out var current) && current is Style updated && !ReferenceEquals(updated, style))
        {
            text.Style = updated;
        }
        var count = VisualTreeHelper.GetChildrenCount(element);
        for (var i = 0; i < count; i++)
        {
            Restyle(VisualTreeHelper.GetChild(element, i), resources);
        }
    }

    /// <summary>Zooms the children of <paramref name="root"/> in the rows at
    /// or after <paramref name="firstRow"/> (the main window keeps row 0, its
    /// title bar, unscaled), following the setting.</summary>
    public static void AttachZoom(Grid root, int firstRow = 0, bool retheme = false)
    {
        var tracked = (new WeakReference<FrameworkElement>(root), retheme);
        Roots.Add(tracked);
        root.Unloaded += (_, _) => Roots.Remove(tracked);
        var originals = new Dictionary<FrameworkElement, (HorizontalAlignment H, VerticalAlignment V, Thickness M)>();
        void Apply()
        {
            var factor = AppSettings.Current.ZoomFactor;
            var top = 0.0;
            for (var row = 0; row < firstRow && row < root.RowDefinitions.Count; row++)
            {
                top += root.RowDefinitions[row].ActualHeight;
            }
            var width = root.ActualWidth;
            var height = Math.Max(0, root.ActualHeight - top);
            foreach (var child in root.Children.OfType<FrameworkElement>().Where(child => Grid.GetRow(child) >= firstRow))
            {
                if (!originals.TryGetValue(child, out var original))
                {
                    originals[child] = original = (child.HorizontalAlignment, child.VerticalAlignment, child.Margin);
                }
                Scale(child, factor, original.H, original.V, original.M, width, height);
            }
        }
        root.SizeChanged += (_, _) => Apply();
        EventHandler changed = (_, _) => Apply();
        AppSettings.Changed += changed;
        root.Unloaded += (_, _) => AppSettings.Changed -= changed;
        Apply();
    }

    /// <summary>A host for a whole window's content (windows without a drawn
    /// title bar), zoomed with the setting.</summary>
    public static Grid Host(UIElement content)
    {
        var host = new Grid();
        host.Children.Add(content);
        AttachZoom(host, retheme: true);
        return host;
    }

    private static void Scale(FrameworkElement element, double factor, HorizontalAlignment horizontal, VerticalAlignment vertical, Thickness margin, double width, double height)
    {
        if (factor == 1)
        {
            if (element.RenderTransform is ScaleTransform)
            {
                element.RenderTransform = null;
                element.Width = double.NaN;
                element.Height = double.NaN;
                element.HorizontalAlignment = horizontal;
                element.VerticalAlignment = vertical;
                element.Margin = margin;
            }
            return;
        }
        element.RenderTransform = new ScaleTransform { ScaleX = factor, ScaleY = factor };
        if (horizontal == HorizontalAlignment.Stretch && vertical == VerticalAlignment.Stretch)
        {
            // Lay out at the unscaled size, then draw it scaled to fill the space.
            element.RenderTransformOrigin = new Windows.Foundation.Point(0, 0);
            element.HorizontalAlignment = HorizontalAlignment.Left;
            element.VerticalAlignment = VerticalAlignment.Top;
            if (width > 0) element.Width = width / factor;
            if (height > 0) element.Height = height / factor;
            // Below 100 % the unscaled size exceeds the cell; widen the slot
            // with negative margins so it is not clipped before scaling.
            element.Margin = factor < 1 && width > 0 && height > 0
                ? new Thickness(margin.Left, margin.Top, margin.Right + width - width / factor, margin.Bottom + height - height / factor)
                : margin;
            return;
        }
        // Centred or edge-aligned content scales around its anchor.
        element.RenderTransformOrigin = new Windows.Foundation.Point(
            horizontal switch { HorizontalAlignment.Left => 0, HorizontalAlignment.Right => 1, _ => 0.5 },
            vertical switch { VerticalAlignment.Top => 0, VerticalAlignment.Bottom => 1, _ => 0.5 });
    }
}
