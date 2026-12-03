using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>
/// Find and replace (MacNoteFind, NSTextFinder) for an editor outside the
/// main note pane: the External notes editor and the Links/Files note pane.
/// The same options, stepping and Replace/Replace All rules as the main
/// window's find bar (MainWindow.Find.cs).
/// </summary>
internal sealed partial class NoteFindBar : UserControl
{
    private readonly NoteEditor _editor;
    private readonly TextBox _find = new() { PlaceholderText = "Find in note" };
    private readonly TextBox _replace = new() { PlaceholderText = "Replace with", Visibility = Visibility.Collapsed };
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center, MinWidth = 64, TextAlignment = TextAlignment.Center };
    private readonly ToggleButton _showReplace = new() { Padding = new Thickness(8, 6, 8, 6), Content = new FontIcon { Glyph = "", FontSize = 12 } };
    private readonly StackPanel _replaceButtons = new() { Orientation = Orientation.Horizontal, Spacing = 6, Visibility = Visibility.Collapsed };
    private readonly CheckBox _inSelection = new() { Content = "In Selection", MinWidth = 0, IsEnabled = false };
    private List<NoteEditor.FindMatch> _matches = [];
    private int _current = -1;
    private FindOptions _options = FindOptions.Default;
    private (int StartBlock, int StartOffset, int EndBlock, int EndOffset)? _scope;

    public NoteFindBar(NoteEditor editor)
    {
        _editor = editor;
        Visibility = Visibility.Collapsed;
        Margin = new Thickness(16, 0, 16, 8);
        _count.Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"];
        AutomationProperties.SetName(_find, "Find in note");
        AutomationProperties.SetName(_replace, "Replace with");
        AutomationProperties.SetName(_showReplace, "Show replace");
        _find.TextChanging += (_, _) => Run(keepPosition: false);
        _find.KeyDown += OnKeyDown;
        _replace.KeyDown += OnKeyDown;
        _showReplace.Click += (_, _) =>
        {
            var show = _showReplace.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            _replace.Visibility = show;
            _replaceButtons.Visibility = show;
        };
        var grid = new Grid { Padding = new Thickness(8), ColumnSpacing = 6, RowSpacing = 6, CornerRadius = new CornerRadius(6), Background = BlockRow.Brush("CardBackgroundFillColorDefaultBrush") };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var column = 0; column < 6; column++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void Add(FrameworkElement element, int column, int row = 0)
        {
            Grid.SetColumn(element, column);
            Grid.SetRow(element, row);
            grid.Children.Add(element);
        }
        Button Icon(string glyph, string name, string tip, Action action)
        {
            var button = new Button { Padding = new Thickness(8, 6, 8, 6), Content = new FontIcon { Glyph = glyph, FontSize = 12 } };
            AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, tip);
            button.Click += (_, _) => action();
            return button;
        }
        var options = new DropDownButton { Padding = new Thickness(8, 6, 8, 6), Content = new FontIcon { Glyph = "", FontSize = 12 }, Flyout = BuildOptions() };
        AutomationProperties.SetName(options, "Find options");
        Add(_find, 0);
        Add(_count, 1);
        Add(Icon("", "Previous match", "Previous (Shift+F3)", () => Step(-1)), 2);
        Add(Icon("", "Next match", "Next (F3)", () => Step(1)), 3);
        Add(_showReplace, 4);
        Add(options, 5);
        Add(Icon("", "Close find", "Close (Esc)", Close), 6);
        Add(_replace, 0, 1);
        var replaceOne = new Button { Content = "Replace" };
        replaceOne.Click += (_, _) => ReplaceOne();
        var replaceAll = new Button { Content = "Replace All" };
        replaceAll.Click += (_, _) => ReplaceAll();
        _replaceButtons.Children.Add(replaceOne);
        _replaceButtons.Children.Add(replaceAll);
        _replaceButtons.Children.Add(_inSelection);
        Grid.SetColumnSpan(_replaceButtons, 6);
        Add(_replaceButtons, 1, 1);
        Content = grid;
        editor.FindRequested += (_, _) => Open();
    }

    /// <summary>Raised with a message for the host's status line (replace results).</summary>
    public event EventHandler<string>? Notice;

    public bool IsOpen => Visibility == Visibility.Visible;

    /// <summary>The query and result line, for tests and hosts.</summary>
    public string Query => _find.Text;

    public string Results => _count.Text;

    /// <summary>Shows the bar (Ctrl+Shift+F) and searches the current text.</summary>
    public void Open(string? query = null)
    {
        _scope = _editor.SelectionScope();
        _inSelection.IsEnabled = _scope is not null;
        _inSelection.IsChecked = false;
        Visibility = Visibility.Visible;
        if (query is not null) _find.Text = query;
        if (!App.Automation)
        {
            _find.Focus(FocusState.Keyboard);
            _find.SelectAll();
        }
        Run(keepPosition: true);
    }

    public void Close()
    {
        Visibility = Visibility.Collapsed;
        _matches = [];
        _current = -1;
        _editor.ClearMatches();
    }

    /// <summary>F3 / Shift+F3; opens the bar when it is closed.</summary>
    public void Step(int step)
    {
        if (!IsOpen)
        {
            Open();
            return;
        }
        if (_matches.Count == 0) return;
        if (TextFind.Step(_current, step, _matches.Count, _options.WrapAround) is not { } next)
        {
            _count.Text = step > 0 ? "No more results" : "No earlier results";
            return;
        }
        _current = next;
        Show();
    }

    private MenuFlyout BuildOptions()
    {
        var menu = new MenuFlyout();
        ToggleMenuFlyoutItem Toggle(string text, Func<FindOptions, bool> get, Func<FindOptions, bool, FindOptions> set)
        {
            var item = new ToggleMenuFlyoutItem { Text = text, IsChecked = get(_options) };
            item.Click += (_, _) =>
            {
                _options = set(_options, item.IsChecked);
                Run(keepPosition: true);
            };
            return item;
        }
        menu.Items.Add(Toggle("Ignore Case", options => options.IgnoreCase, (options, on) => options with { IgnoreCase = on }));
        menu.Items.Add(Toggle("Wrap Around", options => options.WrapAround, (options, on) => options with { WrapAround = on }));
        menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var (text, mode) in new[] { ("Contains", FindMatchMode.Contains), ("Starts With", FindMatchMode.StartsWith), ("Full Word", FindMatchMode.FullWord) })
        {
            var item = new RadioMenuFlyoutItem { Text = text, GroupName = "FindMode", IsChecked = _options.Mode == mode };
            item.Click += (_, _) =>
            {
                _options = _options with { Mode = mode };
                Run(keepPosition: false);
            };
            menu.Items.Add(item);
        }
        return menu;
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Enter when ReferenceEquals(sender, _replace):
                e.Handled = true;
                ReplaceOne();
                break;
            case VirtualKey.Enter:
                e.Handled = true;
                Step(BlockRow.IsDown(VirtualKey.Shift) ? -1 : 1);
                break;
            case VirtualKey.Escape:
                e.Handled = true;
                Close();
                break;
        }
    }

    private void Run(bool keepPosition)
    {
        var previous = _current;
        _matches = _editor.Find(_find.Text, _options);
        _current = _matches.Count == 0 ? -1 : keepPosition ? Math.Clamp(previous, 0, _matches.Count - 1) : 0;
        Show();
    }

    private void Show()
    {
        _count.Text = _find.Text.Length == 0 ? string.Empty
            : _matches.Count == 0 ? "No results"
            : $"{_current + 1} of {_matches.Count}";
        _editor.ShowMatches(_matches, _current, _find.Text.Length);
    }

    private void ReplaceOne()
    {
        if (_current < 0) return;
        if (_editor.Replace(_matches, _find.Text.Length, _replace.Text, _current) == 0)
        {
            Notice?.Invoke(this, "Not replaced: this match spans formatting; edit it directly.");
        }
        Run(keepPosition: true);
    }

    private void ReplaceAll()
    {
        var scope = _inSelection.IsChecked == true ? _scope : null;
        var total = _matches.Count;
        var replaced = _editor.Replace(_matches, _find.Text.Length, _replace.Text, scope: scope);
        if (scope is not null)
        {
            _scope = null;
            _inSelection.IsChecked = false;
            _inSelection.IsEnabled = false;
            Run(keepPosition: false);
            Notice?.Invoke(this, $"Replaced {replaced} match{(replaced == 1 ? "" : "es")} in the selection.");
            return;
        }
        Run(keepPosition: false);
        Notice?.Invoke(this, replaced == total
            ? $"Replaced {replaced} match{(replaced == 1 ? "" : "es")}."
            : $"Replaced {replaced} of {total}; matches that span formatting were skipped.");
    }
}
