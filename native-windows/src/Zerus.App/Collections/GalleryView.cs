using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Rect = Windows.Foundation.Rect;
using Size = Windows.Foundation.Size;
using Zerus.Core;
using Zerus.Core.Collections;
using static Zerus.App.Editor.BlockRow;

namespace Zerus.App.Collections;

/// <summary>Lays children out left to right, wrapping to new rows; every
/// child in a row gets the row's height.</summary>
internal sealed partial class WrapPanel : Panel
{
    public double Spacing { get; set; } = 12;

    protected override Size MeasureOverride(Size availableSize)
    {
        double x = 0, y = 0, row = 0, width = 0;
        foreach (var child in Children)
        {
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > availableSize.Width)
            {
                y += row + Spacing;
                x = 0;
                row = 0;
            }
            x += size.Width + Spacing;
            width = Math.Max(width, x - Spacing);
            row = Math.Max(row, size.Height);
        }
        return new Size(double.IsInfinity(availableSize.Width) ? width : Math.Min(width, availableSize.Width), y + row);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var rows = new List<List<UIElement>>();
        double x = 0;
        foreach (var child in Children)
        {
            if (rows.Count == 0 || (x > 0 && x + child.DesiredSize.Width > finalSize.Width))
            {
                rows.Add([]);
                x = 0;
            }
            rows[^1].Add(child);
            x += child.DesiredSize.Width + Spacing;
        }
        double y = 0;
        foreach (var row in rows)
        {
            var height = row.Max(child => child.DesiredSize.Height);
            x = 0;
            foreach (var child in row)
            {
                child.Arrange(new Rect(x, y, child.DesiredSize.Width, height));
                x += child.DesiredSize.Width + Spacing;
            }
            y += height + Spacing;
        }
        return finalSize;
    }
}

/// <summary>
/// The Gallery layout (<c>MacCollectionBody.gallery</c>): cards with the
/// note's first image as cover, title, excerpt and visible properties,
/// optionally grouped by a property in collapsible sections.
/// </summary>
internal sealed partial class CollectionGalleryView : UserControl
{
    private const int Page = 120;
    private readonly CollectionData _data;

    /// <param name="collapsed">Group ids collapsed by the user (kept by the host).</param>
    public CollectionGalleryView(CollectionData data, HashSet<string> collapsed)
    {
        _data = data;
        var content = new StackPanel { Padding = new Thickness(16), Spacing = 8 };
        var grouping = CollectionValues.GroupingField(data.Fields, data.Controller.Layout, ViewMode.Gallery);
        if (data.Notes.Count == 0)
        {
            content.Children.Add(CollectionCards.Empty("No notes match this view", "Change the filters or add notes to this folder."));
        }
        else if (grouping is null)
        {
            content.Children.Add(Cards(data.Notes));
        }
        else
        {
            foreach (var group in CollectionValues.GalleryGroups(data.Notes, grouping.Name, grouping.Type == PropertyType.Relation ? data.Vault : null))
            {
                var key = grouping.Name.ToLowerInvariant() + ":" + group.Id;
                var section = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, 0, 12) };
                var isCollapsed = collapsed.Contains(key);
                var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                header.Children.Add(new FontIcon { Glyph = isCollapsed ? "" : "", FontSize = 10 });
                var label = GroupLabel(group, grouping);
                header.Children.Add(CollectionCards.Text(label, "BodyStrongTextBlockStyle"));
                header.Children.Add(CollectionCards.Text(CollectionCards.Count(group.Notes.Count), "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"));
                var toggle = new Button
                {
                    Content = header,
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(4),
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, (isCollapsed ? "Expand " : "Collapse ") + label);
                section.Children.Add(toggle);
                var cards = Cards(group.Notes);
                cards.Visibility = isCollapsed ? Visibility.Collapsed : Visibility.Visible;
                section.Children.Add(cards);
                toggle.Click += (_, _) =>
                {
                    var hide = cards.Visibility == Visibility.Visible;
                    cards.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
                    ((FontIcon)header.Children[0]).Glyph = hide ? "" : "";
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, (hide ? "Expand " : "Collapse ") + label);
                    if (hide) collapsed.Add(key);
                    else collapsed.Remove(key);
                };
                content.Children.Add(section);
            }
        }
        Content = new ScrollViewer { Content = content };
    }

    private string GroupLabel(CollectionGroup group, PropertyDefinition field)
    {
        if (group.Value is null) return "No value";
        if (group.Checkbox is { } flag) return flag ? "Checked" : "Unchecked";
        if (group.RelationPath is { } path) return _data.Vault.FirstOrDefault(note => note.Path == path)?.Title ?? group.Value;
        return CollectionCards.Display(group.Value, field, _data.Vault);
    }

    private StackPanel Cards(IReadOnlyList<ScannedNote> notes)
    {
        var host = new StackPanel { Spacing = 12 };
        var panel = new WrapPanel();
        host.Children.Add(panel);
        var shown = 0;
        void More()
        {
            foreach (var note in notes.Skip(shown).Take(Page))
            {
                panel.Children.Add(CollectionCards.Card(note, _data));
            }
            shown = Math.Min(notes.Count, shown + Page);
            if (host.Children.Count > 1) host.Children.RemoveAt(1);
            if (shown < notes.Count)
            {
                var more = new Button { Content = string.Create(CultureInfo.CurrentCulture, $"Show more ({notes.Count - shown} more)") };
                more.Click += (_, _) => More();
                host.Children.Add(more);
            }
        }
        More();
        return host;
    }
}
