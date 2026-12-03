using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zerus.Core;
using Zerus.Core.Collections;
using static Zerus.App.Editor.BlockRow;

namespace Zerus.App.Collections;

/// <summary>
/// The "Sort &amp; filter" panel (macOS <c>MacFilterPanel</c>): sort, Modified
/// range, include archived, property filters with their conditions, match
/// all/any, and the folder filter. Every change applies at once through
/// <see cref="CollectionController.SetFilters"/>.
/// </summary>
internal sealed partial class FilterPanel : UserControl
{
    private readonly CollectionController _controller;
    private readonly Func<IReadOnlyList<ScannedNote>> _scope;
    private readonly StackPanel _content = new() { Spacing = 14, Padding = new Thickness(18) };
    private List<PropertyOption> _options = [];

    public FilterPanel(CollectionController controller, Func<IReadOnlyList<ScannedNote>> scope)
    {
        _controller = controller;
        _scope = scope;
        Content = new ScrollViewer { Content = _content, MaxHeight = 560, Width = 380 };
        Rebuild();
    }

    private CollectionFilters Next() => _controller.Filters.Clone();

    private void Apply(CollectionFilters next, bool rebuild = false)
    {
        _controller.SetFilters(next);
        if (rebuild) Rebuild();
    }

    public void Rebuild()
    {
        var notes = _scope();
        CollectionSchema schema;
        try
        {
            schema = CollectionSchema.Load(_controller.Root);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            schema = CollectionSchema.FromBytes(null);
        }
        _options = CollectionFilters.Options(notes, schema.Effective)
            .Where(option => !option.Name.StartsWith("zerus-", StringComparison.OrdinalIgnoreCase)).ToList();
        var filters = _controller.Filters;
        _content.Children.Clear();

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock { Text = "Sort & filter", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], VerticalAlignment = VerticalAlignment.Center });
        var reset = new Button { Content = "Reset" };
        reset.Click += (_, _) => Apply(new CollectionFilters(CollectionController.Preferred), rebuild: true);
        Grid.SetColumn(reset, 1);
        header.Children.Add(reset);
        _content.Children.Add(header);

        _content.Children.Add(Choice("Sort", Enum.GetValues<NoteSort>(), filters.Sort, CollectionFilters.Label, sort => { var next = Next(); next.Sort = sort; Apply(next); }));
        _content.Children.Add(Choice("Modified", Enum.GetValues<NoteDateRange>(), filters.Date, DateLabel, range => { var next = Next(); next.Date = range; Apply(next); }));
        var archived = new CheckBox { Content = "Include archived", IsChecked = filters.IncludeArchived };
        archived.Click += (_, _) => { var next = Next(); next.IncludeArchived = archived.IsChecked == true; Apply(next); };
        _content.Children.Add(archived);
        _content.Children.Add(new Border { Height = 1, Background = Brush("DividerStrokeColorDefaultBrush") });

        var properties = new Grid();
        properties.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        properties.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        properties.Children.Add(new TextBlock { Text = "Properties", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], VerticalAlignment = VerticalAlignment.Center });
        var addMenu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        foreach (var option in _options.Where(option => !filters.Properties.Any(filter => string.Equals(filter.Name, option.Name, StringComparison.OrdinalIgnoreCase))))
        {
            var item = new MenuFlyoutItem { Text = option.Name };
            item.Click += (_, _) => { var next = Next(); next.Properties.Add(new PropertyFilter(option.Name)); Apply(next, rebuild: true); };
            addMenu.Items.Add(item);
        }
        var add = new DropDownButton { Content = "Add filter", Flyout = addMenu, IsEnabled = addMenu.Items.Count > 0 };
        Grid.SetColumn(add, 1);
        properties.Children.Add(add);
        _content.Children.Add(properties);
        if (filters.Properties.Count == 0 && _options.Count == 0)
        {
            _content.Children.Add(Caption("No properties in this collection."));
        }
        if (filters.Properties.Count > 0)
        {
            var any = new ToggleSwitch { Header = "Match any property filter", IsOn = filters.MatchAnyProperty };
            any.Toggled += (_, _) => { if (any.IsOn != _controller.Filters.MatchAnyProperty) { var next = Next(); next.MatchAnyProperty = any.IsOn; Apply(next); } };
            _content.Children.Add(any);
        }
        for (var index = 0; index < filters.Properties.Count; index++)
        {
            _content.Children.Add(PropertyCard(index));
        }

        var folders = notes.Where(note => !NoteOperations.IsTrashed(note.Path)).Select(note => note.Folder).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        if (folders.Count > 1 || filters.Folders.Count > 0)
        {
            var list = new StackPanel { Spacing = 2 };
            foreach (var folder in folders.Union(filters.Folders))
            {
                var box = new CheckBox { Content = folder.Length == 0 ? "Vault root" : folder, IsChecked = filters.Folders.Contains(folder), MinHeight = 28 };
                box.Click += (_, _) =>
                {
                    var next = Next();
                    if (box.IsChecked == true) next.Folders.Add(folder);
                    else next.Folders.Remove(folder);
                    Apply(next);
                };
                list.Children.Add(box);
            }
            _content.Children.Add(new Expander
            {
                Header = filters.Folders.Count == 0 ? "Folders" : string.Create(CultureInfo.CurrentCulture, $"Folders ({filters.Folders.Count})"),
                Content = list,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                IsExpanded = filters.Folders.Count > 0,
            });
        }
        _content.Children.Add(Caption(_controller.IsFolder
            ? "Filters affect this folder and are shared through the vault. Match any combines property filters with OR; the other controls still apply. The folder filter stays on this PC."
            : "Filters affect this collection on this PC. Match any combines property filters with OR; the other controls still apply."));
    }

    private static TextBlock Caption(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        Foreground = Brush("TextFillColorSecondaryBrush"),
    };

    private static ComboBox Choice<T>(string header, IEnumerable<T> values, T selected, Func<T, string> label, Action<T> changed) where T : struct
    {
        var box = new ComboBox { Header = header, HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var value in values)
        {
            box.Items.Add(new ComboBoxItem { Content = label(value), Tag = value });
            if (EqualityComparer<T>.Default.Equals(value, selected)) box.SelectedIndex = box.Items.Count - 1;
        }
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is ComboBoxItem { Tag: T value }) changed(value); };
        AutomationName(box, header);
        return box;
    }

    private static void AutomationName(DependencyObject element, string name) =>
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, name);

    private Border PropertyCard(int index)
    {
        var filter = _controller.Filters.Properties[index];
        var option = _options.FirstOrDefault(item => string.Equals(item.Name, filter.Name, StringComparison.OrdinalIgnoreCase));
        var card = new StackPanel { Spacing = 10 };
        var title = new Grid();
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        title.Children.Add(new TextBlock { Text = filter.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var remove = new Button { Content = new FontIcon { Glyph = "", FontSize = 11 }, Padding = new Thickness(6), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0) };
        AutomationName(remove, "Remove " + filter.Name + " filter");
        ToolTipService.SetToolTip(remove, "Remove filter");
        remove.Click += (_, _) => { var next = Next(); next.Properties.RemoveAt(index); Apply(next, rebuild: true); };
        Grid.SetColumn(remove, 1);
        title.Children.Add(remove);
        card.Children.Add(title);

        // Edits one property filter of a fresh copy of the current filters.
        void Edit(Action<PropertyFilter> change, bool rebuild = false)
        {
            var next = Next();
            change(next.Properties[index]);
            Apply(next, rebuild);
        }

        var modes = new List<(string Id, string Label)> { ("present", "Has property"), ("values", "Accepted values"), ("empty", "Is empty"), ("not-empty", "Is not empty") };
        if (option?.IsCheckbox == true || filter.Condition is PropertyCondition.Checked or PropertyCondition.Unchecked)
        {
            modes.Add(("checked", "Is checked"));
            modes.Add(("unchecked", "Is unchecked"));
        }
        if (option?.IsNumber == true || filter.Condition == PropertyCondition.Number) modes.Add(("number", "Number comparison"));
        if (option?.IsDate == true || filter.DateComparison is not null || filter.Condition == PropertyCondition.RelativeDate)
        {
            modes.Add(("relative-date", "Relative date"));
            modes.Add(("date", "Date comparison"));
        }
        var current = filter.Condition switch
        {
            PropertyCondition.Empty => "empty",
            PropertyCondition.NotEmpty => "not-empty",
            PropertyCondition.Checked => "checked",
            PropertyCondition.Unchecked => "unchecked",
            PropertyCondition.Number => "number",
            PropertyCondition.RelativeDate => "relative-date",
            _ => filter.DateComparison is not null ? "date" : filter.Values is null ? "present" : "values",
        };
        var compare = new ComboBox { Header = "Compare", HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationName(compare, filter.Name + " comparison");
        foreach (var (id, label) in modes)
        {
            compare.Items.Add(new ComboBoxItem { Content = label, Tag = id });
            if (id == current) compare.SelectedIndex = compare.Items.Count - 1;
        }
        compare.SelectionChanged += (_, _) =>
        {
            if (compare.SelectedItem is not ComboBoxItem { Tag: string id } || id == current) return;
            Edit(target =>
            {
                target.Condition = id switch
                {
                    "empty" => PropertyCondition.Empty,
                    "not-empty" => PropertyCondition.NotEmpty,
                    "checked" => PropertyCondition.Checked,
                    "unchecked" => PropertyCondition.Unchecked,
                    "number" => PropertyCondition.Number,
                    "relative-date" => PropertyCondition.RelativeDate,
                    _ => null,
                };
                target.DateComparison = id == "date" ? PropertyDateComparison.On : null;
                target.Values = id == "values" ? [] : null;
                if (id == "date" && target.Date.Length == 0) target.Date = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }, rebuild: true);
        };
        card.Children.Add(compare);

        if (filter.Condition == PropertyCondition.Number)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(Choice("Number", Enum.GetValues<NumberComparison>(), filter.NumberComparison, NumberLabel, value => Edit(target => target.NumberComparison = value, rebuild: true)));
            var number = new TextBox { Header = "Value", Text = filter.Number, Width = 90 };
            number.TextChanged += (_, _) => Edit(target => target.Number = number.Text);
            row.Children.Add(number);
            if (filter.NumberComparison == NumberComparison.Between)
            {
                var end = new TextBox { Header = "and", Text = filter.EndNumber, Width = 90 };
                end.TextChanged += (_, _) => Edit(target => target.EndNumber = end.Text);
                row.Children.Add(end);
            }
            card.Children.Add(row);
            if (!filter.IsComplete) card.Children.Add(Caption("Enter a number."));
        }
        else if (filter.Condition == PropertyCondition.RelativeDate)
        {
            card.Children.Add(Choice("Range", Enum.GetValues<RelativeDate>(), filter.RelativeDate, RelativeLabel, value => Edit(target => target.RelativeDate = value)));
        }
        else if (filter.Condition is null && filter.DateComparison is { } comparison)
        {
            card.Children.Add(Choice("Date", Enum.GetValues<PropertyDateComparison>(), comparison, ComparisonLabel, value => Edit(target => target.DateComparison = value, rebuild: true)));
            card.Children.Add(DateField("Date", filter.Date, value => Edit(target => target.Date = value)));
            if (comparison == PropertyDateComparison.Between)
            {
                card.Children.Add(DateField("End date", filter.EndDate, value => Edit(target => target.EndDate = value)));
            }
        }
        else if (filter.Condition is null && filter.Values is { } accepted)
        {
            var values = (option?.Values ?? new HashSet<CollectionValue>()).Union(accepted).OrderBy(value => value.Id, StringComparer.Ordinal);
            foreach (var value in values)
            {
                // MacFilterPanel: date options read in the chosen date format (MacDateLabel).
                var box = new CheckBox { Content = option?.IsDate == true ? Models.DateDisplay.Display(value.Value) : ValueLabel(value), IsChecked = accepted.Contains(value), MinHeight = 28 };
                box.Click += (_, _) => Edit(target =>
                {
                    target.Values ??= [];
                    if (box.IsChecked == true) target.Values.Add(value);
                    else target.Values.Remove(value);
                }, rebuild: accepted.Count == 0 || (accepted.Count == 1 && box.IsChecked != true));
                card.Children.Add(box);
            }
            if (accepted.Count == 0) card.Children.Add(Caption("Choose one or more accepted values."));
        }
        return new Border { Child = card, Padding = new Thickness(12), CornerRadius = new CornerRadius(8), Background = Brush("CardBackgroundFillColorSecondaryBrush") };
    }

    private static CalendarDatePicker DateField(string header, string value, Action<string> changed)
    {
        var picker = new CalendarDatePicker { Header = header, HorizontalAlignment = HorizontalAlignment.Stretch, FirstDayOfWeek = Windows.Globalization.DayOfWeek.Monday, DateFormat = Models.DateDisplay.PickerFormat };
        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            picker.Date = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue));
        }
        picker.DateChanged += (_, args) =>
        {
            if (args.NewDate is { } date) changed(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        };
        AutomationName(picker, header);
        return picker;
    }

    /// <summary>Relation values read as their link label.</summary>
    private static string ValueLabel(CollectionValue value)
    {
        if (value.Kind == CollectionValueKind.Checkbox) return value.Value == "true" ? "Checked" : "Unchecked";
        var text = value.Label;
        if (text.StartsWith("[[", StringComparison.Ordinal) && text.EndsWith("]]", StringComparison.Ordinal))
        {
            text = text[2..^2];
            var bar = text.IndexOf('|', StringComparison.Ordinal);
            if (bar >= 0) text = text[(bar + 1)..];
        }
        return text;
    }

    public static string DateLabel(NoteDateRange range) => range switch
    {
        NoteDateRange.Today => "Today",
        NoteDateRange.Week => "Last 7 days",
        NoteDateRange.Month => "Last 30 days",
        _ => "Any time",
    };

    private static string NumberLabel(NumberComparison comparison) => comparison switch
    {
        NumberComparison.Equal => "=",
        NumberComparison.NotEqual => "≠",
        NumberComparison.Greater => ">",
        NumberComparison.GreaterOrEqual => "≥",
        NumberComparison.Less => "<",
        NumberComparison.LessOrEqual => "≤",
        _ => "Between",
    };

    private static string ComparisonLabel(PropertyDateComparison comparison) => comparison switch
    {
        PropertyDateComparison.On => "On",
        PropertyDateComparison.Before => "Before",
        PropertyDateComparison.After => "After",
        PropertyDateComparison.OnOrBefore => "On or before",
        PropertyDateComparison.OnOrAfter => "On or after",
        _ => "Between",
    };

    private static string RelativeLabel(RelativeDate range) => range switch
    {
        RelativeDate.Overdue => "Before today",
        RelativeDate.Today => "Today",
        RelativeDate.Tomorrow => "Tomorrow",
        RelativeDate.Yesterday => "Yesterday",
        RelativeDate.Next7 => "Next 7 days",
        RelativeDate.Last7 => "Last 7 days",
        RelativeDate.ThisWeek => "This week",
        RelativeDate.ThisMonth => "This month",
        RelativeDate.Next30 => "Next 30 days",
        RelativeDate.Last30 => "Last 30 days",
        _ => "After today",
    };
}
