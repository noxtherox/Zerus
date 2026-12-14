using Microsoft.UI.Xaml.Media;
using Zerus.App.Models;

namespace Zerus.App.Editor;

/// <summary>Note typography from the Editor settings (macOS
/// <c>MacTypography</c>/<c>MacNoteLayout</c>). Presentation only: nothing here
/// changes the Markdown.</summary>
internal static class EditorStyle
{
    private static readonly FontFamily Serif = new("Georgia, Cambria");
    // Windows has no system rounded face; Segoe UI Variable Display is the closest built-in.
    private static readonly FontFamily Rounded = new("Segoe UI Variable Display, Segoe UI");

    private static AppSettings Settings => AppSettings.Current;

    public static double Scale => Settings.NoteTextSize / 100.0;
    public static double BodySize => 15 * Scale;
    public static double LineHeight => Settings.LineHeight;

    /// <summary>Paragraph spacing multiplier from Settings (MacTypography.paragraphSpacing).</summary>
    public static double ParagraphSpacingRatio => Settings.ParagraphSpacing;

    /// <summary>Space after a paragraph, in pixels.</summary>
    public static double ParagraphSpacing => BodySize * Settings.ParagraphSpacing;

    public static FontFamily Family => Settings.NoteFont switch
    {
        "serif" => Serif,
        "rounded" => Rounded,
        _ => FontFamily.XamlAutoFontFamily,
    };

    /// <summary>MacNoteLayout.contentWidth: (viewport − 92) × width%.</summary>
    public static double ContentWidth(double viewport) => Math.Max(1, (viewport - 92) * Settings.NoteWidth / 100.0);

    public static bool Centered => Settings.NoteAlignment != "left";

    // ---- MacTypography extras (Settings › Editor › Advanced typography) ----

    /// <summary>Justified body text (headings stay left-aligned).</summary>
    public static bool Justified => Settings.NoteJustified;

    /// <summary>First-line indent of root body paragraphs, in pixels.</summary>
    public static double FirstLineIndent => BodySize * Settings.NoteFirstLineIndent;

    /// <summary>Extra space above headings, in pixels.</summary>
    public static double HeadingSpacing => BodySize * Settings.NoteHeadingSpacing;

    /// <summary>Space after a list item: 2 px when lists are tight, else the paragraph spacing.</summary>
    public static double ListItemSpacing => Settings.NoteTightLists ? 2 * Scale : Math.Max(2 * Scale, ParagraphSpacing / 2);

    /// <summary>The active light/dark palette (colour roles), or null for system colours.</summary>
    public static Dictionary<string, string>? Palette { get; set; }

    /// <summary>Whether the window currently shows the dark theme (from the
    /// Appearance setting, not the Windows theme).</summary>
    public static bool Dark { get; set; }

    /// <summary>
    /// The editor's colours. Application resources follow the Windows theme,
    /// not the theme chosen in Settings, so the Fluent values are resolved
    /// here for <see cref="Dark"/>, with palette colours taking precedence.
    /// </summary>
    public static Brush? Override(string key)
    {
        var palette = key switch
        {
            "TextFillColorPrimaryBrush" => ThemePresets.Color(Palette, "text"),
            "AccentTextFillColorPrimaryBrush" => ThemePresets.Color(Palette, "link"),
            "AccentFillColorDefaultBrush" => ThemePresets.Color(Palette, "accent"),
            _ => null,
        };
        if (palette is not null)
        {
            return Solid(palette);
        }
        // Fluent 2 theme colours (Common_themeresources_any.xaml).
        var (light, dark) = key switch
        {
            "TextFillColorPrimaryBrush" => (0xE4000000u, 0xFFFFFFFFu),
            "TextFillColorSecondaryBrush" => (0x9E000000u, 0xC5FFFFFFu),
            "TextFillColorTertiaryBrush" => (0x72000000u, 0x8BFFFFFFu),
            "SubtleFillColorSecondaryBrush" => (0x09000000u, 0x0FFFFFFFu),
            "DividerStrokeColorDefaultBrush" => (0x14000000u, 0x15FFFFFFu),
            _ => (0u, 0u),
        };
        if (light != 0)
        {
            var value = Dark ? dark : light;
            return new SolidColorBrush(Windows.UI.Color.FromArgb((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value));
        }
        if (key is "AccentTextFillColorPrimaryBrush" or "AccentFillColorDefaultBrush")
        {
            var settings = new Windows.UI.ViewManagement.UISettings();
            var type = key == "AccentFillColorDefaultBrush"
                ? (Dark ? Windows.UI.ViewManagement.UIColorType.AccentLight2 : Windows.UI.ViewManagement.UIColorType.AccentDark1)
                : (Dark ? Windows.UI.ViewManagement.UIColorType.AccentLight3 : Windows.UI.ViewManagement.UIColorType.AccentDark2);
            return new SolidColorBrush(settings.GetColorValue(type));
        }
        return null;
    }

    private static SolidColorBrush? Solid(Windows.UI.Color? color) => color is { } value ? new SolidColorBrush(value) : null;
}
