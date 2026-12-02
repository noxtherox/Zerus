using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zerus.App.Models;
using Zerus.Core;
using Zerus.Core.Collections;
using static Zerus.App.Editor.BlockRow;

namespace Zerus.App.Collections;

/// <summary>What a collection view shows and how it acts on the window.</summary>
internal sealed class CollectionData
{
    public required CollectionController Controller { get; init; }

    /// <summary>The filtered, sorted notes of the collection.</summary>
    public required IReadOnlyList<ScannedNote> Notes { get; init; }

    /// <summary>Every note of the vault (relations, identifiers).</summary>
    public required IReadOnlyList<ScannedNote> Vault { get; init; }

    public required CollectionSchema Schema { get; init; }

    /// <summary><c>MacWorkspace.collectionFields</c>.</summary>
    public required List<PropertyDefinition> Fields { get; init; }

    /// <summary>Opens a note in the list and editor.</summary>
    public required Action<string> Open { get; init; }

    /// <summary>Writes a note's new content if it is still at the given
    /// revision (recording history), then refreshes the window.</summary>
    public required Func<string, string, string, Task> Write { get; init; }

    /// <summary>Shows a message above the view, with an optional Undo.</summary>
    public required Action<InfoBarSeverity, string, Func<Task>?> Report { get; init; }

    public string Root => Controller.Root;
}

/// <summary>Cards, property summaries and value labels shared by the views
/// (<c>MacCollectionBody.card</c>, <c>propertySummary</c>, <c>display</c>).</summary>
internal static class CollectionCards
{
    public static string DateFormat => AppSettings.Current.DateFormat;

    /// <summary>A value as the views show it: dates in the chosen format,
    /// relations by the related note's title.</summary>
    public static string Display(string value, PropertyDefinition field, IReadOnlyList<ScannedNote> vault)
    {
        if (field.Type == PropertyType.Date) return PropertyEditing.FormatDay(value, DateFormat);
        if (field.Type == PropertyType.Checkbox) return value == "true" ? "Checked" : value == "false" ? "Unchecked" : value;
        if (field.Type == PropertyType.Relation)
        {
            return string.Join(", ", value.Split(", ").Select(part => RelationTitle(part, vault)));
        }
        return value;
    }

    private static string RelationTitle(string text, IReadOnlyList<ScannedNote> vault)
    {
        var inner = text.StartsWith("[[", StringComparison.Ordinal) && text.EndsWith("]]", StringComparison.Ordinal) ? text[2..^2] : text;
        var bar = inner.IndexOf('|', StringComparison.Ordinal);
        if (bar >= 0) return inner[(bar + 1)..];
        var target = inner.Split('#')[0];
        if (target.StartsWith("zerus:", StringComparison.Ordinal))
        {
            return Guid.TryParse(target[6..], out var id) ? vault.FirstOrDefault(note => note.Id == id)?.Title ?? "Unavailable note" : "Unavailable note";
        }
        return vault.FirstOrDefault(note => note.Title.Equals(target, StringComparison.OrdinalIgnoreCase)
            || note.Path.Equals(target.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? target : target + ".md", StringComparison.OrdinalIgnoreCase))?.Title ?? target;
    }

    public static string ColumnTitle(string? value, PropertyDefinition field, IReadOnlyList<ScannedNote> vault) =>
        value is null ? "No value" : Display(value, field, vault);

    public static TextBlock Text(string text, string style = "BodyTextBlockStyle", string? brush = null, int lines = 1) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources[style],
        Foreground = brush is null ? Brush("TextFillColorPrimaryBrush") : Brush(brush),
        TextTrimming = TextTrimming.CharacterEllipsis,
        TextWrapping = lines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap,
        MaxLines = lines,
    };

    /// <summary>"Name: value" lines for the visible properties.</summary>
    public static void AddSummary(Panel panel, ScannedNote note, CollectionData data, int lines = 2)
    {
        foreach (var field in CollectionValues.VisibleFields(data.Fields, data.Controller.Layout))
        {
            var cell = CollectionValues.Cell(note, field, DateFormat, data.Vault);
            if (cell.Kind == TableCellKind.Empty) continue;
            var line = Text(field.Name + ": " + cell.Text, "CaptionTextBlockStyle", "TextFillColorSecondaryBrush", lines);
            ToolTipService.SetToolTip(line, line.Text);
            panel.Children.Add(line);
        }
    }

    /// <summary>A gallery/board card: title, cover image, excerpt, properties.</summary>
    public static StackPanel CardContent(ScannedNote note, CollectionData data, bool cover = true)
    {
        var content = new StackPanel { Spacing = 6 };
        var title = Text(note.Title, "BodyStrongTextBlockStyle", lines: 2);
        if (note.Pinned)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(new FontIcon { Glyph = FolderItem.PinGlyph, FontSize = 11, Foreground = Brush("AccentTextFillColorPrimaryBrush") });
            row.Children.Add(title);
            content.Children.Add(row);
        }
        else
        {
            content.Children.Add(title);
        }
        if (cover && CollectionValues.Cover(note, data.Root) is { Candidates.Count: > 0 } found)
        {
            content.Children.Add(CoverImage(found, note, data.Root));
        }
        var excerpt = new NoteItem(note).Excerpt;
        if (excerpt.Length > 0)
        {
            content.Children.Add(Text(excerpt, "CaptionTextBlockStyle", "TextFillColorSecondaryBrush", 3));
        }
        AddSummary(content, note, data);
        return content;
    }

    private static Border CoverImage(GalleryCover cover, ScannedNote note, string root)
    {
        var image = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (cover.Caption.Length > 0)
        {
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(image, cover.Caption);
        }
        var frame = new Border { Height = 130, CornerRadius = new CornerRadius(6), Child = image, Background = Brush("SubtleFillColorSecondaryBrush") };
        frame.Loaded += async (_, _) =>
        {
            if (image.Source is not null) return;
            if (await Editor.NoteImages.LoadAsync(cover.Reference, note.Path, root) is { } loaded)
            {
                image.Source = loaded.Bitmap;
            }
            else
            {
                frame.Visibility = Visibility.Collapsed;
            }
        };
        return frame;
    }

    /// <summary>A clickable card that opens its note.</summary>
    public static Button Card(ScannedNote note, CollectionData data, double width = 240)
    {
        var button = new Button
        {
            Content = CardContent(note, data),
            Width = width,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
            VerticalAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(8),
            Background = Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Brush("CardStrokeColorDefaultBrush"),
            Tag = note.Path,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, note.Title);
        button.Click += (_, _) => data.Open(note.Path);
        return button;
    }

    public static string Count(int count) => count.ToString(CultureInfo.CurrentCulture);

    public static TextBlock Empty(string title, string message)
    {
        return new TextBlock
        {
            Text = title + "\n" + message,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(24, 48, 24, 24),
            Foreground = Brush("TextFillColorSecondaryBrush"),
        };
    }

    public static Button IconButton(string glyph, string name, Action click, bool enabled = true)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 11 },
            Padding = new Thickness(6, 4, 6, 4),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            IsEnabled = enabled,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        button.Click += (_, _) => click();
        return button;
    }
}
