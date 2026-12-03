using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Zerus.App;

/// <summary>
/// Brushes for the Settings window's own theme. Code-created brushes looked
/// up in <c>Application.Current.Resources</c> always follow the app (Windows)
/// theme, so with Appearance set to Light on a dark Windows theme the grey
/// captions turned light grey on a light window. These are the Fluent
/// (WinUI common theme resources) values for the window's theme instead.
/// </summary>
internal sealed partial class SettingsWindow
{
    private static readonly string[] ThemedKeys =
    [
        "TextFillColorPrimaryBrush",
        "TextFillColorSecondaryBrush",
        "TextFillColorTertiaryBrush",
        "TextFillColorDisabledBrush",
        "CardBackgroundFillColorDefaultBrush",
        "CardStrokeColorDefaultBrush",
        "ControlStrokeColorDefaultBrush",
    ];

    private bool? _themedDark;

    /// <summary>Whether this window shows dark: Appearance, else the app theme.</summary>
    private static bool WindowDark => Settings.Appearance switch
    {
        "dark" => true,
        "light" => false,
        _ => Application.Current.RequestedTheme == ApplicationTheme.Dark,
    };

    private static bool AppDark => Application.Current.RequestedTheme == ApplicationTheme.Dark;

    /// <summary>The Fluent value of a theme brush for this window's theme.</summary>
    internal static Brush ThemeBrush(string key) =>
        FluentBrush(key, WindowDark) ?? (Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush ? brush : new SolidColorBrush(Microsoft.UI.Colors.Gray));

    private static SolidColorBrush? FluentBrush(string key, bool dark)
    {
        uint? argb = (key, dark) switch
        {
            ("TextFillColorPrimaryBrush", false) => 0xE4000000,
            ("TextFillColorPrimaryBrush", true) => 0xFFFFFFFF,
            ("TextFillColorSecondaryBrush", false) => 0x9E000000,
            ("TextFillColorSecondaryBrush", true) => 0xC5FFFFFF,
            ("TextFillColorTertiaryBrush", false) => 0x72000000,
            ("TextFillColorTertiaryBrush", true) => 0x8BFFFFFF,
            ("TextFillColorDisabledBrush", false) => 0x5C000000,
            ("TextFillColorDisabledBrush", true) => 0x5DFFFFFF,
            ("CardBackgroundFillColorDefaultBrush", false) => 0xB3FFFFFF,
            ("CardBackgroundFillColorDefaultBrush", true) => 0x0DFFFFFF,
            ("CardStrokeColorDefaultBrush", false) => 0x0F000000,
            ("CardStrokeColorDefaultBrush", true) => 0x19000000,
            ("ControlStrokeColorDefaultBrush", false) => 0x0F000000,
            ("ControlStrokeColorDefaultBrush", true) => 0x12FFFFFF,
            _ => null,
        };
        return argb is { } value
            ? new SolidColorBrush(Windows.UI.Color.FromArgb((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value))
            : null;
    }

    /// <summary>Rebuilds the page when the window's light/dark theme changes,
    /// so brushes chosen for the previous theme are replaced.</summary>
    private void RefreshThemedPage()
    {
        var dark = WindowDark;
        if (_themedDark is { } previous && previous != dark) Refresh();
        _themedDark = dark;
    }

    /// <summary>Pages built by shared helpers (Properties, Version history)
    /// still take the app-wide brush instances; swap those for this window's
    /// theme. Only the exact shared instances are replaced, so control
    /// templates, which resolve their own theme resources, are untouched.</summary>
    private void RethemePage(object? sender, object e)
    {
        var dark = WindowDark;
        if (dark == AppDark || _scroller.Content is not DependencyObject content) return;
        var shared = new Dictionary<Brush, Brush>(ReferenceEqualityComparer.Instance);
        foreach (var key in ThemedKeys)
        {
            if (Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush && FluentBrush(key, dark) is { } themed)
            {
                shared[brush] = themed;
            }
        }
        Retheme(content, shared);
    }

    private static void Retheme(DependencyObject element, Dictionary<Brush, Brush> shared)
    {
        switch (element)
        {
            case TextBlock text when text.Foreground is { } foreground && shared.TryGetValue(foreground, out var themed):
                text.Foreground = themed;
                break;
            case Panel panel when panel.Background is { } background && shared.TryGetValue(background, out var themed):
                panel.Background = themed;
                break;
            case Border border:
                if (border.Background is { } fill && shared.TryGetValue(fill, out var themedFill)) border.Background = themedFill;
                if (border.BorderBrush is { } stroke && shared.TryGetValue(stroke, out var themedStroke)) border.BorderBrush = themedStroke;
                break;
        }
        var count = VisualTreeHelper.GetChildrenCount(element);
        for (var i = 0; i < count; i++)
        {
            Retheme(VisualTreeHelper.GetChild(element, i), shared);
        }
    }
}
