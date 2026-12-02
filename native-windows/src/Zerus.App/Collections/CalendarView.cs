using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zerus.Core;
using Zerus.Core.Collections;
using static Zerus.App.Editor.BlockRow;

namespace Zerus.App.Collections;

/// <summary>
/// The Calendar layout (<c>MacCollectionBody.calendar</c>): a Monday-first
/// month grid of notes by a date property, with previous/next month and
/// Today, and an Undated list.
/// </summary>
internal sealed partial class CollectionCalendarView : UserControl
{
    private const double CellWidth = 130;
    private readonly CollectionData _data;
    private readonly Func<DateOnly> _month;
    private readonly Action<DateOnly> _setMonth;

    /// <param name="month">The first day of the shown month (kept by the host).</param>
    public CollectionCalendarView(CollectionData data, Func<DateOnly> month, Action<DateOnly> setMonth)
    {
        _data = data;
        _month = month;
        _setMonth = setMonth;
        Render();
    }

    private void Render()
    {
        if (CollectionValues.CalendarField(_data.Fields, _data.Controller.Layout) is not { } field)
        {
            Content = CollectionCards.Empty("Choose a date property", "Notes appear on their property’s date. Notes without a date stay in Undated.");
            return;
        }
        var month = _month();
        var buckets = CollectionValues.Calendar(_data.Notes, field.Name, month.Year, month.Month);
        var layout = new StackPanel { Spacing = 16, Padding = new Thickness(16) };

        var navigation = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        navigation.Children.Add(CollectionCards.IconButton("", "Previous month", () => Shift(-1)));
        var title = CollectionCards.Text(month.ToString("MMMM yyyy", CultureInfo.CurrentCulture), "SubtitleTextBlockStyle");
        title.VerticalAlignment = VerticalAlignment.Center;
        title.MinWidth = 170;
        title.TextAlignment = TextAlignment.Center;
        navigation.Children.Add(title);
        navigation.Children.Add(CollectionCards.IconButton("", "Next month", () => Shift(1)));
        var today = new Button { Content = "Today" };
        today.Click += (_, _) => { _setMonth(First(DateOnly.FromDateTime(DateTime.Today))); Render(); };
        navigation.Children.Add(today);
        layout.Children.Add(navigation);

        var body = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        var grid = new Grid();
        for (var column = 0; column < 7; column++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(CellWidth) });
        }
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
        var names = new[] { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };
        for (var column = 0; column < 7; column++)
        {
            var label = CollectionCards.Text(names[column], "CaptionTextBlockStyle");
            label.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(label, column);
            grid.Children.Add(label);
        }
        var leading = ((int)month.DayOfWeek + 6) % 7;
        var start = month.AddDays(-leading);
        var current = DateOnly.FromDateTime(DateTime.Today);
        for (var row = 0; row < 6; row++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = 115 });
            for (var column = 0; column < 7; column++)
            {
                var day = start.AddDays(row * 7 + column);
                var cell = DayCell(day, day.Month == month.Month && day.Year == month.Year, day == current, buckets);
                Grid.SetRow(cell, row + 1);
                Grid.SetColumn(cell, column);
                grid.Children.Add(cell);
            }
        }
        body.Children.Add(grid);

        var undated = new StackPanel { Spacing = 10 };
        undated.Children.Add(CollectionCards.Text("Undated", "BodyStrongTextBlockStyle"));
        foreach (var note in buckets.Dated.GetValueOrDefault(string.Empty) ?? [])
        {
            undated.Children.Add(CollectionCards.Card(note, _data, 196));
        }
        body.Children.Add(new Border
        {
            Child = undated,
            Width = 220,
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(9),
            Background = Brush("SubtleFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Top,
        });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(undated, "Undated");
        layout.Children.Add(body);
        Content = new ScrollViewer
        {
            Content = layout,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
    }

    private Border DayCell(DateOnly day, bool inMonth, bool isToday, CalendarBuckets buckets)
    {
        var panel = new StackPanel { Spacing = 4 };
        var frame = new Border
        {
            Child = panel,
            Padding = new Thickness(7),
            BorderThickness = new Thickness(0.5),
            BorderBrush = Brush("DividerStrokeColorDefaultBrush"),
            Background = inMonth ? Brush("CardBackgroundFillColorDefaultBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        if (!inMonth)
        {
            return frame;
        }
        var notes = buckets.Dated.GetValueOrDefault(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) ?? [];
        var header = new Grid();
        var number = CollectionCards.Text(day.Day.ToString(CultureInfo.CurrentCulture), "CaptionTextBlockStyle", isToday ? "AccentTextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
        if (isToday) number.FontWeight = Microsoft.UI.Text.FontWeights.Bold;
        header.Children.Add(number);
        panel.Children.Add(header);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(frame,
            day.ToString("D", CultureInfo.CurrentCulture) + (notes.Count == 0 ? string.Empty : string.Create(CultureInfo.CurrentCulture, $", {notes.Count} notes")));
        foreach (var note in notes.Take(2))
        {
            panel.Children.Add(Entry(note));
        }
        if (notes.Count > 2)
        {
            var list = new StackPanel { Spacing = 4, Width = 260 };
            list.Children.Add(CollectionCards.Text(day.ToString("D", CultureInfo.CurrentCulture), "BodyStrongTextBlockStyle"));
            foreach (var note in notes)
            {
                list.Children.Add(Entry(note));
            }
            var more = new Button
            {
                Content = string.Create(CultureInfo.CurrentCulture, $"{notes.Count} notes"),
                Padding = new Thickness(2),
                FontSize = 12,
                Flyout = new Flyout { Content = new ScrollViewer { Content = list, MaxHeight = 400 } },
            };
            panel.Children.Add(more);
        }
        return frame;
    }

    private Button Entry(ScannedNote note)
    {
        var content = new StackPanel { Spacing = 3 };
        content.Children.Add(CollectionCards.Text(note.Title, "CaptionTextBlockStyle", lines: 2));
        CollectionCards.AddSummary(content, note, _data, lines: 1);
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(5),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(0),
            Background = Tint(Brush("AccentFillColorDefaultBrush")),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, note.Title);
        button.Click += (_, _) => _data.Open(note.Path);
        return button;
    }

    /// <summary>The accent at 15% opacity, like the Mac's day entries.</summary>
    private static SolidColorBrush Tint(Brush accent) =>
        accent is SolidColorBrush solid
            ? new SolidColorBrush(solid.Color) { Opacity = 0.18 }
            : new SolidColorBrush(Microsoft.UI.Colors.Gray) { Opacity = 0.18 };

    private void Shift(int months)
    {
        _setMonth(_month().AddMonths(months));
        Render();
    }

    public static DateOnly First(DateOnly day) => new(day.Year, day.Month, 1);
}
