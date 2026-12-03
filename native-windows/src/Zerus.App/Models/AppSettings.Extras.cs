namespace Zerus.App.Models;

/// <summary>A palette saved under a name (macOS <c>MacNamedTheme</c>).</summary>
public sealed class SavedTheme
{
    public string Name { get; set; } = string.Empty;
    public Dictionary<string, string> Palette { get; set; } = [];
}

/// <summary>Interface scale, typography extras and saved themes (macOS
/// <c>MacInterfaceZoom</c>, <c>MacInterfaceText</c>, <c>MacTypography</c>,
/// <c>MacThemePreferences</c>). Per device, like every other preference.</summary>
public sealed partial class AppSettings
{
    /// <summary>Scales the whole window content (controls, spacing and text).</summary>
    public int InterfaceZoom { get; set; } = 100;

    /// <summary>Resizes interface text only; note content keeps <see cref="NoteTextSize"/>.</summary>
    public int InterfaceTextSize { get; set; } = 100;

    public bool NoteJustified { get; set; }

    /// <summary>Stored for parity with macOS; WinUI text has no hyphenation.</summary>
    public bool NoteHyphenation { get; set; }

    /// <summary>First-line indent of root body paragraphs, in ems.</summary>
    public double NoteFirstLineIndent { get; set; }

    /// <summary>Extra space above headings, in ems.</summary>
    public double NoteHeadingSpacing { get; set; }

    public bool NoteTightLists { get; set; }

    /// <summary>Named palettes (MacThemePreferences.saved); names unique ignoring case.</summary>
    public List<SavedTheme>? SavedThemes { get; set; }

    public static readonly int[] ZoomOptions = [80, 90, 100, 110, 125, 150];
    public static readonly double[] FirstLineIndents = [0, 1, 1.5, 2];
    public static readonly double[] HeadingSpacings = [0, 0.5, 1, 1.5];

    /// <summary>MacTypography.Preset: line height and paragraph spacing together.</summary>
    public static readonly (string Key, string Title, double LineHeight, double ParagraphSpacing)[] SpacingPresets =
    [
        ("compact", "Compact", 1.3, 0.25),
        ("comfortable", "Comfortable", 1.5, 0.5),
        ("spacious", "Spacious", 1.8, 1),
    ];

    public static int ValidatedScale(int value) => ZoomOptions.Contains(value) ? value : 100;

    [System.Text.Json.Serialization.JsonIgnore]
    public double ZoomFactor => ValidatedScale(InterfaceZoom) / 100.0;

    [System.Text.Json.Serialization.JsonIgnore]
    public double TextFactor => ValidatedScale(InterfaceTextSize) / 100.0;

    /// <summary>The matching spacing preset key, or "custom".</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string SpacingPreset => SpacingPresets.FirstOrDefault(preset => preset.LineHeight == LineHeight && preset.ParagraphSpacing == ParagraphSpacing).Key ?? "custom";

    /// <summary>Resets every typography preference (macOS "Reset typography").</summary>
    public void ResetTypography()
    {
        NoteFont = "system";
        LineHeight = 1.5;
        ParagraphSpacing = 0.5;
        NoteJustified = false;
        NoteHyphenation = false;
        NoteFirstLineIndent = 0;
        NoteHeadingSpacing = 0;
        NoteTightLists = false;
    }
}
