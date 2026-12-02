using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Zerus.App.Editor;

namespace Zerus.App;

/// <summary>Find and replace in the open note (macOS ⇧⌘F, MacNoteFind).</summary>
public sealed partial class MainWindow
{
    private List<NoteEditor.FindMatch> _matches = [];
    private int _currentMatch = -1;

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
        if (_session is null) return;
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
        _matches = Editor.Find(FindBox.Text);
        _currentMatch = _matches.Count == 0 ? -1 : keepPosition ? Math.Clamp(previous, 0, _matches.Count - 1) : 0;
        ShowFindState();
    }

    private void StepMatch(int step)
    {
        if (FindBar.Visibility != Visibility.Visible)
        {
            OpenFind();
            return;
        }
        if (_matches.Count == 0) return;
        _currentMatch = (_currentMatch + step + _matches.Count) % _matches.Count;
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
        var total = _matches.Count;
        var replaced = Editor.Replace(_matches, FindBox.Text.Length, ReplaceBox.Text);
        RunFind(keepPosition: false);
        ShowStatus(InfoBarSeverity.Informational, "Replace All",
            replaced == total
                ? $"Replaced {replaced} match{(replaced == 1 ? "" : "es")}."
                : $"Replaced {replaced} of {total}; matches that span formatting were skipped.");
    }
}
