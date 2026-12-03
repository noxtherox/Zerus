using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Zerus.App.Editor;
using Zerus.Core.Editing;

namespace Zerus.App;

/// <summary>Find and replace in the open note (macOS ⇧⌘F, MacNoteFind).</summary>
public sealed partial class MainWindow
{
    private List<NoteEditor.FindMatch> _matches = [];
    private int _currentMatch = -1;
    // The Mac find bar's options (NSTextFinder): Ignore Case, Wrap Around, Contains / Starts With / Full Word.
    private FindOptions _findOptions = FindOptions.Default;
    // The selection when find opened, for Replace All "In Selection".
    private (int StartBlock, int StartOffset, int EndBlock, int EndOffset)? _findScope;

    /// <summary>The options menu (built in code: radio and toggle items).</summary>
    private void BuildFindOptions()
    {
        if (FindOptionsButton.Flyout is not null) return;
        var menu = new MenuFlyout();
        ToggleMenuFlyoutItem Toggle(string text, Func<FindOptions, bool> get, Func<FindOptions, bool, FindOptions> set)
        {
            var item = new ToggleMenuFlyoutItem { Text = text, IsChecked = get(_findOptions) };
            item.Click += (_, _) =>
            {
                _findOptions = set(_findOptions, item.IsChecked);
                RunFind(keepPosition: true);
            };
            return item;
        }
        menu.Items.Add(Toggle("Ignore Case", options => options.IgnoreCase, (options, on) => options with { IgnoreCase = on }));
        menu.Items.Add(Toggle("Wrap Around", options => options.WrapAround, (options, on) => options with { WrapAround = on }));
        menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var (text, mode) in new[] { ("Contains", FindMatchMode.Contains), ("Starts With", FindMatchMode.StartsWith), ("Full Word", FindMatchMode.FullWord) })
        {
            var item = new RadioMenuFlyoutItem { Text = text, GroupName = "FindMode", IsChecked = _findOptions.Mode == mode };
            item.Click += (_, _) =>
            {
                _findOptions = _findOptions with { Mode = mode };
                RunFind(keepPosition: false);
            };
            menu.Items.Add(item);
        }
        FindOptionsButton.Flyout = menu;
    }

    private void AddFindShortcuts()
    {
        if (Content is not UIElement root) return;
        void Shortcut(VirtualKeyModifiers modifiers, VirtualKey key, Action action)
        {
            var accelerator = new KeyboardAccelerator { Modifiers = modifiers, Key = key };
            accelerator.Invoked += (_, args) =>
            {
                args.Handled = true;
                action();
            };
            root.KeyboardAccelerators.Add(accelerator);
        }
        Shortcut(VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, VirtualKey.F, OpenFind);
        Shortcut(VirtualKeyModifiers.None, VirtualKey.F3, () => StepMatch(1));
        Shortcut(VirtualKeyModifiers.Shift, VirtualKey.F3, () => StepMatch(-1));
    }

    private void OpenFind()
    {
        // External notes and the Links/Files note pane have their own find bar.
        if (OpenShownFind()) return;
        if (_session is null) return;
        BuildFindOptions();
        _findScope = Editor.SelectionScope();
        ReplaceInSelection.IsEnabled = _findScope is not null;
        ReplaceInSelection.IsChecked = false;
        FindBar.Visibility = Visibility.Visible;
        if (!App.Automation)
        {
            FindBox.Focus(FocusState.Keyboard);
            FindBox.SelectAll();
        }
        RunFind(keepPosition: true);
    }

    private void FindClose_Click(object sender, RoutedEventArgs e) => CloseFind();

    private void CloseFind()
    {
        FindBar.Visibility = Visibility.Collapsed;
        _matches = [];
        _currentMatch = -1;
        Editor.ClearMatches();
    }

    private void FindBox_TextChanging(TextBox sender, TextBoxTextChangingEventArgs args) => RunFind(keepPosition: false);

    private void FindBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Enter when ReferenceEquals(sender, ReplaceBox):
                e.Handled = true;
                ReplaceOne_Click(sender, new RoutedEventArgs());
                break;
            case VirtualKey.Enter:
                e.Handled = true;
                StepMatch(BlockRow.IsDown(VirtualKey.Shift) ? -1 : 1);
                break;
            case VirtualKey.Escape:
                e.Handled = true;
                CloseFind();
                break;
        }
    }

    private void FindNext_Click(object sender, RoutedEventArgs e) => StepMatch(1);

    private void FindPrevious_Click(object sender, RoutedEventArgs e) => StepMatch(-1);

    private void ReplaceToggle_Changed(object sender, RoutedEventArgs e)
    {
        var show = ReplaceToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ReplaceBox.Visibility = show;
        ReplaceButtons.Visibility = show;
    }

    private void RunFind(bool keepPosition)
    {
        var previous = _currentMatch;
        _matches = Editor.Find(FindBox.Text, _findOptions);
        _currentMatch = _matches.Count == 0 ? -1 : keepPosition ? Math.Clamp(previous, 0, _matches.Count - 1) : 0;
        ShowFindState();
    }

    private void StepMatch(int step)
    {
        if (StepShownFind(step)) return;
        if (FindBar.Visibility != Visibility.Visible)
        {
            OpenFind();
            return;
        }
        if (_matches.Count == 0) return;
        // Without Wrap Around, stepping past the last (or first) match stays put.
        if (TextFind.Step(_currentMatch, step, _matches.Count, _findOptions.WrapAround) is not { } next)
        {
            FindCount.Text = step > 0 ? "No more results" : "No earlier results";
            return;
        }
        _currentMatch = next;
        ShowFindState();
    }

    private void ShowFindState()
    {
        FindCount.Text = FindBox.Text.Length == 0 ? string.Empty
            : _matches.Count == 0 ? "No results"
            : $"{_currentMatch + 1} of {_matches.Count}";
        Editor.ShowMatches(_matches, _currentMatch, FindBox.Text.Length);
    }

    private void ReplaceOne_Click(object sender, RoutedEventArgs e)
    {
        if (_currentMatch < 0) return;
        var replaced = Editor.Replace(_matches, FindBox.Text.Length, ReplaceBox.Text, _currentMatch);
        if (replaced == 0)
        {
            ShowStatus(InfoBarSeverity.Informational, "Not replaced", "This match spans formatting; edit it directly.");
        }
        RunFind(keepPosition: true);
    }

    private void ReplaceAll_Click(object sender, RoutedEventArgs e)
    {
        var scope = ReplaceInSelection.IsChecked == true ? _findScope : null;
        var total = _matches.Count;
        var replaced = Editor.Replace(_matches, FindBox.Text.Length, ReplaceBox.Text, scope: scope);
        if (scope is not null)
        {
            // The selection's offsets moved with the replacements.
            _findScope = null;
            ReplaceInSelection.IsChecked = false;
            ReplaceInSelection.IsEnabled = false;
            RunFind(keepPosition: false);
            ShowStatus(InfoBarSeverity.Informational, "Replace All in Selection", $"Replaced {replaced} match{(replaced == 1 ? "" : "es")} in the selection.");
            return;
        }
        RunFind(keepPosition: false);
        ShowStatus(InfoBarSeverity.Informational, "Replace All",
            replaced == total
                ? $"Replaced {replaced} match{(replaced == 1 ? "" : "es")}."
                : $"Replaced {replaced} of {total}; matches that span formatting were skipped.");
    }
}
