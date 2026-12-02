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
/// Today, and an Undated list. A day's number opens the day sheet
/// (<c>selectedDay</c>): every note on that day, each with Edit date….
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
                var cell = DayCell(day, day.Month == month.Month && day.Year == month.Year, day == current, buckets, field);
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
            var card = CollectionCards.Card(note, _data, 196);
            card.ContextFlyout = DateMenu(note, field);
            undated.Children.Add(card);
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

    private Border DayCell(DateOnly day, bool inMonth, bool isToday, CalendarBuckets buckets, PropertyDefinition field)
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
        // The day's number (and "N notes" past two) opens the day sheet.
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var number = CollectionCards.Text(day.Day.ToString(CultureInfo.CurrentCulture), "CaptionTextBlockStyle", isToday ? "AccentTextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
        if (isToday) number.FontWeight = Microsoft.UI.Text.FontWeights.Bold;
        header.Children.Add(number);
        if (notes.Count > 2)
        {
            var count = CollectionCards.Text(string.Create(CultureInfo.CurrentCulture, $"{notes.Count} notes"), "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
            count.FontSize = 11;
            count.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(count, 1);
            header.Children.Add(count);
        }
        var open = new Button
        {
            Content = header,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(3, 1, 3, 1),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        var label = day.ToString("D", CultureInfo.CurrentCulture) + (notes.Count == 0 ? string.Empty : string.Create(CultureInfo.CurrentCulture, $", {notes.Count} notes"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(open, label);
        ToolTipService.SetToolTip(open, "Show this day");
        open.Click += async (_, _) => await ShowDayAsync(day, field);
        panel.Children.Add(open);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(frame, label);
        foreach (var note in notes.Take(2))
        {
            var entry = Entry(note);
            entry.ContextFlyout = DateMenu(note, field);
            panel.Children.Add(entry);
        }
        return frame;
    }

    /// <summary>The day sheet: the day's notes, each opening on click, with
    /// Edit date… to move it to another day.</summary>
    private async Task ShowDayAsync(DateOnly day, PropertyDefinition field)
    {
        var notes = CollectionValues.Calendar(_data.Notes, field.Name, day.Year, day.Month).Dated
            .GetValueOrDefault(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) ?? [];
        var list = new StackPanel { Spacing = 10 };
        ContentDialog? dialog = null;
        // Runs once the sheet has closed: only one dialog can be open at a time.
        Func<Task>? next = null;
        foreach (var note in notes)
        {
            var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(12), CornerRadius = new CornerRadius(8), Background = Brush("SubtleFillColorSecondaryBrush") };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var content = new StackPanel { Spacing = 5 };
            content.Children.Add(CollectionCards.Text(note.Title, "BodyStrongTextBlockStyle", lines: 2));
            CollectionCards.AddSummary(content, note, _data);
            var open = new Button
            {
                Content = content,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(open, note.Title);
            open.Click += (_, _) =>
            {
                next = () =>
                {
                    _data.Activate(note.Path);
                    return Task.CompletedTask;
                };
                dialog?.Hide();
            };
            row.Children.Add(open);
            var edit = new Button { Content = "Edit date…", VerticalAlignment = VerticalAlignment.Center };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(edit, "Edit date for " + note.Title);
            edit.Click += (_, _) =>
            {
                next = () => _data.EditCell(note.Path, field);
                dialog?.Hide();
            };
            Grid.SetColumn(edit, 1);
            row.Children.Add(edit);
            list.Children.Add(row);
        }
        if (notes.Count == 0)
        {
            list.Children.Add(CollectionCards.Text("No notes on this day.", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));
        }
        dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = day.ToString("D", CultureInfo.CurrentCulture),
            Content = new ScrollViewer { Content = list, MaxHeight = 380, Width = 500, Padding = new Thickness(0, 0, 12, 0) },
            CloseButtonText = "Done",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ActualTheme,
        };
        await dialog.ShowAsync();
        if (next is not null) await next();
    }

    /// <summary>The note menu's "Edit date…" in Calendar.</summary>
    private MenuFlyout DateMenu(ScannedNote note, PropertyDefinition field)
    {
        var menu = new MenuFlyout();
        var open = new MenuFlyoutItem { Text = "Open note" };
        open.Click += (_, _) => _data.Open(note.Path);
        menu.Items.Add(open);
        var edit = new MenuFlyoutItem { Text = "Edit date…" };
        edit.Click += async (_, _) => await _data.EditCell(note.Path, field);
        menu.Items.Add(edit);
        return menu;
    }

    private Button Entry(ScannedNote note)
    {
        var content = new StackPanel { Spacing = 3 };
        content.Children.Add(CollectionCards.Text(note.Title, "CaptionTextBlockStyle", lines: 2));
        var selected = _data.Selected().Contains(note.Path);
        CollectionCards.AddSummary(content, note, _data, lines: 1);
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(5),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(0),
            Background = CollectionCards.Tint(selected ? 0.3 : 0.12),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, note.Title);
        button.Click += (_, _) => _data.Activate(note.Path);
        _data.Watch(set => button.Background = CollectionCards.Tint(set.Contains(note.Path) ? 0.3 : 0.12));
        return button;
    }

    private void Shift(int months)
    {
        _setMonth(_month().AddMonths(months));
        Render();
    }

    public static DateOnly First(DateOnly day) => new(day.Year, day.Month, 1);
}
