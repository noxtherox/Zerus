using Zerus.Core.Properties;

namespace Zerus.Core.Tests;

/// <summary>The inspector's property rows (MacInspectorPropertyRow).</summary>
public sealed class PropertyRowsTests
{
    private static List<PropertyField> Fields(string content, params PropertyDefinition[] definitions) =>
        PropertyEditing.Fields(definitions, content);

    private static PropertyField Field(string content, string name, params PropertyDefinition[] definitions) =>
        Fields(content, definitions).Single(field => field.Name == name);

    private static PropertyDefinition Definition(string name, PropertyType type) => new(name, type, string.Empty, [], false, false);

    [Fact]
    public void GlyphsAreDistinctPerType()
    {
        var types = Enum.GetValues<PropertyType>();
        var glyphs = types.Select(PropertyRows.Glyph).ToList();
        Assert.Equal(types.Length, glyphs.Distinct().Count());
        Assert.All(glyphs, glyph => Assert.True(glyph.Length == 1 && glyph[0] >= '\uE000' && glyph[0] <= '\uF8FF'));
        Assert.Equal("\uE71B", PropertyRows.Glyph(PropertyType.Url));
        Assert.Equal("\uE73A", PropertyRows.Glyph(PropertyType.Checkbox));
    }

    [Fact]
    public void KindsFollowTheMacValueView()
    {
        const string note = "---\nDone: true\nTags: [a, b]\nSite: https://example.com/x\nCount: 3\nBlank: \"\"\nNested:\n  key: value\n---\nBody\n";
        Assert.Equal(PropertyRowKind.Checkbox, PropertyRows.Kind(Field(note, "Done")));
        Assert.Equal(PropertyRowKind.Chips, PropertyRows.Kind(Field(note, "Tags")));
        Assert.Equal(PropertyRowKind.Link, PropertyRows.Kind(Field(note, "Site", Definition("Site", PropertyType.Url))));
        Assert.Equal(PropertyRowKind.Text, PropertyRows.Kind(Field(note, "Count")));
        Assert.Equal(PropertyRowKind.Empty, PropertyRows.Kind(Field(note, "Blank")));
        Assert.Equal(PropertyRowKind.Preserved, PropertyRows.Kind(Field(note, "Nested")));
        // A defined checkbox without a value still toggles in place; other missing values are empty.
        Assert.Equal(PropertyRowKind.Checkbox, PropertyRows.Kind(Field(note, "Reviewed", Definition("Reviewed", PropertyType.Checkbox))));
        Assert.Equal(PropertyRowKind.Empty, PropertyRows.Kind(Field(note, "Link", Definition("Link", PropertyType.Url))));
        Assert.False(PropertyRows.Editable(Field(note, "Nested")));
        Assert.True(PropertyRows.Editable(Field(note, "Tags")));
    }

    [Fact]
    public void ChipsListItemsOrTheScalarValue()
    {
        const string note = "---\nTags: [alpha, beta]\nStage: Draft\n---\n";
        Assert.Equal(["alpha", "beta"], PropertyRows.Chips(Field(note, "Tags")));
        Assert.Equal(["Draft"], PropertyRows.Chips(Field(note, "Stage", Definition("Stage", PropertyType.List))));
    }

    [Fact]
    public void ToggleWritesACheckboxValue()
    {
        var definition = Definition("Done", PropertyType.Checkbox);
        const string note = "---\nDone: false\n---\nBody\n";
        var on = PropertyEditing.Set(note, "Done", PropertyRows.Toggle(true), definition);
        Assert.Equal("---\nDone: true\n---\nBody\n", on);
        Assert.Equal(note, PropertyEditing.Set(on, "Done", PropertyRows.Toggle(false), definition));
    }

    [Theory]
    [InlineData("https://example.com/a?b=1", "https://example.com/a?b=1")]
    [InlineData(" http://example.com ", "http://example.com/")]
    [InlineData("mailto:someone@example.com", "mailto:someone@example.com")]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("file:///C:/Windows/notepad.exe", null)]
    [InlineData("ftp://example.com/file", null)]
    [InlineData("example.com", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void OnlyWebAndMailLinksOpen(string? value, string? expected) =>
        Assert.Equal(expected, PropertyRows.OpenableUrl(value)?.AbsoluteUri);

    [Theory]
    [InlineData("https://www.example.com/", "example.com")]
    [InlineData("https://www.example.com/docs/page", "example.com/docs/page")]
    [InlineData("mailto:someone@example.com", "mailto:someone@example.com")]
    [InlineData("not a url", "not a url")]
    public void ShortUrlDropsSchemeAndWww(string value, string expected) => Assert.Equal(expected, PropertyRows.ShortUrl(value));
}
