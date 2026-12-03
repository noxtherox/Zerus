namespace Zerus.Core.Properties;

/// <summary>How the inspector shows a property's value (MacInspectorPropertyRow.valueView).</summary>
public enum PropertyRowKind
{
    /// <summary>YAML the inspector does not edit ("Preserved YAML" on the Mac).</summary>
    Preserved,
    /// <summary>A check box that toggles in place.</summary>
    Checkbox,
    Empty,
    /// <summary>One chip per item.</summary>
    Chips,
    /// <summary>A link that opens on click, with a trailing edit button.</summary>
    Link,
    Text,
}

/// <summary>
/// Pure rules behind the inspector's property rows (MacInspectorPropertyRow,
/// NativePropertyType.inspectorIcon): type glyphs, which value view to show,
/// list chips and the links that open in the default browser.
/// </summary>
public static class PropertyRows
{
    /// <summary>Segoe Fluent Icons glyphs for the Mac's SF Symbols.</summary>
    public static string Glyph(PropertyType type) => type switch
    {
        PropertyType.Text => "",        // text.alignleft → AlignLeft
        PropertyType.Url => "",         // link → Link
        PropertyType.Number => "",      // number → Calculator
        PropertyType.Date => "",        // calendar → Calendar
        PropertyType.Checkbox => "",    // checkmark.square → CheckboxComposite
        PropertyType.List => "",        // list.bullet → BulletedList
        PropertyType.Relation => "",    // arrow.triangle.branch → the Relations header glyph
        _ => "",                        // questionmark.square.dashed → Unknown
    };

    public static PropertyRowKind Kind(PropertyField field)
    {
        if (field.Complex) return PropertyRowKind.Preserved;
        if (field.Type == PropertyType.Checkbox) return PropertyRowKind.Checkbox;
        if (!field.HasValue || (string.IsNullOrEmpty(field.Display) && field.Items.Count == 0)) return PropertyRowKind.Empty;
        if (field.Type == PropertyType.List) return PropertyRowKind.Chips;
        if (field.Type == PropertyType.Url) return PropertyRowKind.Link;
        return PropertyRowKind.Text;
    }

    /// <summary>The chips of a list value: its items, or the single scalar value.</summary>
    public static List<string> Chips(PropertyField field)
    {
        var items = field.Items.Where(item => item.Length > 0).ToList();
        if (items.Count == 0 && field.Display is { Length: > 0 } display) items.Add(display);
        return items;
    }

    /// <summary>Whether the row (not only its menu) is editable: the Mac
    /// edits on click except preserved YAML, relations and unsupported values.</summary>
    public static bool Editable(PropertyField field) =>
        !field.Complex && field.Type is not (PropertyType.Relation or PropertyType.Unsupported);

    /// <summary>The value written when a checkbox row is toggled in place.</summary>
    public static PropertyInput Toggle(bool on) => new(PropertyType.Checkbox, Checked: on);

    /// <summary>The address a URL value opens: absolute http, https or mailto
    /// only (like links in the editor); anything else stays plain text.</summary>
    public static Uri? OpenableUrl(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || !Uri.TryCreate(text, UriKind.Absolute, out var uri)) return null;
        return uri.Scheme is "http" or "https" or "mailto" ? uri : null;
    }

    /// <summary>MacInspectorPropertyRow.shortURL: host without <c>www.</c>
    /// plus the path; values without a host are shown unchanged.</summary>
    public static string ShortUrl(string text)
    {
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0) return text;
        var path = uri.AbsolutePath == "/" ? string.Empty : Uri.UnescapeDataString(uri.AbsolutePath);
        return uri.Host.Replace("www.", string.Empty, StringComparison.Ordinal) + path;
    }
}
