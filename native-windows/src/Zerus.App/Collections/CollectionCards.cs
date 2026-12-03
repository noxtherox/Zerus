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

    /// <summary>The notes chosen for bulk actions (the window's selection),
    /// read live.</summary>
    public Func<IReadOnlySet<string>> Selected { get; init; } = () => new HashSet<string>();

    /// <summary>Selection mode is on: clicking a note toggles it.</summary>
    public Func<bool> Selecting { get; init; } = () => false;

    /// <summary>Adds a note to the selection or removes it (entering selection mode).</summary>
    public Action<string> Toggle { get; init; } = _ => { };

    /// <summary>Edits one property of a note (<c>editCell</c>): the property
    /// sheet, or the relation picker for relations.</summary>
    public Func<string, PropertyDefinition, Task> EditCell { get; init; } = (_, _) => Task.CompletedTask;

    /// <summary>Moves Kanban cards (<c>prepareBoardDrop</c>/<c>moveBoardCard</c>):
    /// paths, the Group by property and the target column (null: No value).</summary>
    public Func<List<string>, PropertyDefinition, string?, Task> MoveCards { get; init; } = (_, _, _) => Task.CompletedTask;

    /// <summary>Records a control that shows a note's selected state, so a
    /// selection change restyles it without rebuilding the view.</summary>
    public Action<string, FrameworkElement> Mark { get; init; } = (_, _) => { };

    /// <summary>Runs an update whenever the selection changes (for check
    /// glyphs and counts that aren't plain tints).</summary>
    public Action<Action<IReadOnlySet<string>>> Watch { get; init; } = _ => { };

    /// <summary>Selects every note of the view (true) or clears the selection.</summary>
    public Action<bool> SelectAll { get; init; } = _ => { };

    /// <summary>Esc (<c>clearCollectionSelection</c>): clears the selection
    /// and leaves selection mode.</summary>
    public Action ClearSelection { get; init; } = () => { };

    /// <summary>Opens a note in a new tab (middle-click, Open in New Tab).</summary>
    public Action<string> OpenInNewTab { get; init; } = _ => { };

    /// <summary>The window's full note menu (MacWorkspaceView noteMenu), built
    /// fresh for each request.</summary>
    public Func<ScannedNote, MenuFlyout> NoteMenu { get; init; } = _ => new MenuFlyout();

    public string Root => Controller.Root;

    /// <summary><c>activateCollectionNote</c>: in selection mode, or with
    /// Ctrl held, a click toggles the note; otherwise it opens.</summary>
    public void Activate(string path)
    {
        var control = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (Selecting() || control) Toggle(path);
        else Open(path);
    }

    /// <summary><c>boardSelection</c>: the selected notes of
    /// <paramref name="scope"/> when <paramref name="path"/> is one of
    /// them, else just that note.</summary>
    public List<string> Selection(string path, IReadOnlyList<ScannedNote> scope)
    {
        var selected = Selected();
        return selected.Contains(path) ? scope.Where(note => selected.Contains(note.Path)).Select(note => note.Path).ToList() : [path];
    }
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

    /// <summary>Selected notes get the accent tint (<c>MacCollectionBody.card</c>).</summary>
    public static void Restyle(FrameworkElement element, bool selected)
    {
        var row = element.Tag is "row";
        Brush background = selected ? Tint(0.14) : row ? new SolidColorBrush(Microsoft.UI.Colors.Transparent) : Brush("CardBackgroundFillColorDefaultBrush");
        var border = selected ? Brush("AccentFillColorDefaultBrush") : Brush("CardStrokeColorDefaultBrush");
        switch (element)
        {
            case Control control:
                control.Background = background;
                if (!row) control.BorderBrush = border;
                break;
            case Border frame:
                frame.Background = background;
                if (!row) frame.BorderBrush = border;
                break;
            case Panel panel:
                panel.Background = background;
                break;
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(element, selected ? "Selected" : string.Empty);
    }

    /// <summary>The accent colour at <paramref name="opacity"/>.</summary>
    public static SolidColorBrush Tint(double opacity) =>
        Brush("AccentFillColorDefaultBrush") is SolidColorBrush solid
            ? new SolidColorBrush(solid.Color) { Opacity = opacity }
            : new SolidColorBrush(Microsoft.UI.Colors.Gray) { Opacity = opacity };

    /// <summary>A clickable card that opens its note (or toggles it in selection mode).</summary>
    public static Button Card(ScannedNote note, CollectionData data, double width = 240, Func<IEnumerable<MenuFlyoutItemBase>>? extras = null)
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
        button.Click += (_, _) => data.Activate(note.Path);
        AttachNoteMenu(button, data, note, extras);
        Restyle(button, data.Selected().Contains(note.Path));
        data.Mark(note.Path, button);
        return button;
    }

    /// <summary>UI tests: shows a rendered note's context menu (UI Automation
    /// can't right-click).</summary>
    internal static readonly Dictionary<string, Action> TestMenus = new(StringComparer.Ordinal);

    /// <summary>The layout's note menu (<c>.contextMenu { noteMenu }</c>):
    /// the window's full note menu, then the layout's own items.</summary>
    public static MenuFlyout NoteMenu(CollectionData data, ScannedNote note, Func<IEnumerable<MenuFlyoutItemBase>>? extras = null)
    {
        var menu = data.NoteMenu(note);
        var added = extras?.Invoke().ToList() ?? [];
        if (added.Count > 0)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
            foreach (var item in added) menu.Items.Add(item);
        }
        return menu;
    }

    /// <summary>Right-click (or the context-menu key) shows the note menu,
    /// built when requested; middle-click opens the note in a new tab
    /// (<c>MacAlternateOpen</c>).</summary>
    public static void AttachNoteMenu(FrameworkElement target, CollectionData data, ScannedNote note, Func<IEnumerable<MenuFlyoutItemBase>>? extras = null)
    {
        target.ContextRequested += (_, args) =>
        {
            args.Handled = true;
            var menu = NoteMenu(data, note, extras);
            if (args.TryGetPosition(target, out var point)) menu.ShowAt(target, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = point });
            else menu.ShowAt(target);
        };
        // The element shown last wins: layouts re-render (e.g. on resize).
        if (App.Automation) target.Loaded += (_, _) => TestMenus[note.Path] = () => NoteMenu(data, note, extras).ShowAt(target);
        target.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) =>
        {
            if (!e.GetCurrentPoint(target).Properties.IsMiddleButtonPressed) return;
            e.Handled = true;
            data.OpenInNewTab(note.Path);
        }), handledEventsToo: true);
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
