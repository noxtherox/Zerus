using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Zerus.Core;

namespace Zerus.App.Editor;

/// <summary>
/// Note link suggestions while typing "@" or "[[" (macOS
/// MacNoteLinkCompletion): up to eight matching notes plus "Create …" when
/// no title matches exactly. Up/Down move, Enter or Tab insert a stable
/// <c>[[zerus:id|Title]]</c> link, Esc closes. The text box keeps focus.
/// The link picker (Note Link Suggestions) adds a "Find a note" field and
/// says "No matching notes." when nothing matches.
/// </summary>
internal sealed class LinkCompletion
{
    private readonly Popup _popup = new() { IsLightDismissEnabled = false, ShouldConstrainToRootBounds = false };
    private readonly StackPanel _list = new() { Spacing = 0 };
    private readonly TextBox _search = new() { PlaceholderText = "Find a note", Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 4), IsSpellCheckEnabled = false };
    private readonly TextBlock _empty = new() { Text = "No matching notes.", FontSize = 12, Opacity = 0.65, Margin = new Thickness(8), Visibility = Visibility.Collapsed };
    private readonly List<(ScannedNote? Note, string Query)> _choices = [];
    private int _index;
    private EditBox? _box;
    private int _start;
    // The link picker (toolbar › Note Link Suggestions): inserts through its owner.
    private Action<string>? _insert;
    private Action? _dismissed;
    private bool _choosing;

    public LinkCompletion()
    {
        var title = new TextBlock { Text = "Link a note", FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Opacity = 0.65, Margin = new Thickness(6, 2, 6, 4) };
        var hint = new TextBlock { Text = "↑↓ Choose · Enter Insert · Esc Dismiss", FontSize = 11, Opacity = 0.65, Margin = new Thickness(6, 4, 6, 2) };
        var panel = new StackPanel();
        panel.Children.Add(title);
        panel.Children.Add(_search);
        panel.Children.Add(_list);
        panel.Children.Add(_empty);
        panel.Children.Add(hint);
        _popup.Child = new Border
        {
            Child = panel,
            Padding = new Thickness(4),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            MinWidth = 260,
            MaxWidth = 420,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_search, "Find a note");
        _search.TextChanged += (_, _) =>
        {
            if (_insert is not null && _popup.IsOpen) Fill(_search.Text);
        };
        _search.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is VirtualKey.Up or VirtualKey.Down or VirtualKey.Enter or VirtualKey.Tab or VirtualKey.Escape && Key(e.Key)) e.Handled = true;
        };
        _popup.Closed += (_, _) =>
        {
            // Light dismiss of the picker gives the caret back to its owner.
            if (_insert is null || _choosing) return;
            var dismissed = _dismissed;
            _insert = null;
            _dismissed = null;
            dismissed?.Invoke();
        };
    }

    /// <summary>All notes of the open vault (set by the window).</summary>
    public Func<IReadOnlyList<ScannedNote>>? Notes { get; set; }

    /// <summary>Creates (or finds) a note with a title; returns it.</summary>
    public Func<string, Task<ScannedNote?>>? Create { get; set; }

    public bool IsOpen => _popup.IsOpen;

    /// <summary>The picker's search text and listed titles, for test reports.</summary>
    internal string Describe() => (_insert is null ? "suggestions" : "picker query=" + _search.Text)
        + " choices=" + string.Join("|", _choices.Select(choice => choice.Note is null ? "+" + choice.Query : NoteOperations.AppleTitle(choice.Note.Path, choice.Note.Content)))
        + (_empty.Visibility == Visibility.Visible ? " empty=" + _empty.Text : string.Empty);

    /// <summary>Re-evaluates the trigger after the text changed.</summary>
    public void Update(EditBox box)
    {
        if (_insert is not null) return;
        if (!Zerus.App.Models.AppSettings.Current.NoteLinkShortcuts || Notes is null || box.SelectionLength != 0)
        {
            Close();
            return;
        }
        var caret = box.SelectionStart;
        var text = box.Text.Replace("\r", "\n", StringComparison.Ordinal);
        if (caret > text.Length || NoteOperations.LinkTrigger(text[..caret]) is not { } trigger)
        {
            Close();
            return;
        }
        _box = box;
        _start = trigger.Start;
        _search.Visibility = Visibility.Collapsed;
        Fill(trigger.Query);
        if (_choices.Count == 0)
        {
            Close();
            return;
        }
        var rect = box.GetRectFromCharacterIndex(Math.Max(0, Math.Min(caret, box.Text.Length) - 1), trailingEdge: true);
        Open(box.Control, rect, manual: false);
    }

    /// <summary>
    /// The link picker (MacMarkdown showNoteLinks(automatic: false)): a "Find
    /// a note" field starting with <paramref name="query"/> (the selected
    /// text), shown whether or not the "@"/"[[" shortcuts are on. Choosing
    /// passes the note link to <paramref name="insert"/>; dismissing calls
    /// <paramref name="dismissed"/>.
    /// </summary>
    public void ShowManual(FrameworkElement anchor, Windows.Foundation.Rect caret, string query, Action<string> insert, Action? dismissed = null)
    {
        if (Notes is null) return;
        Close();
        _insert = insert;
        _dismissed = dismissed;
        _search.Visibility = Visibility.Visible;
        _search.Text = query.Replace('\r', ' ').Replace('\n', ' ');
        _search.Select(_search.Text.Length, 0);
        Fill(_search.Text);
        Open(anchor, caret, manual: true);
        // UI tests run behind the user's windows; never take text focus there.
        if (!App.Automation) _search.Focus(FocusState.Programmatic);
    }

    /// <summary>Test hook: types into the picker's search field.</summary>
    internal void SearchForTest(string text) => _search.Text = text;

    private void Fill(string rawQuery)
    {
        _choices.Clear();
        foreach (var note in NoteOperations.LinkCandidates(Notes!(), rawQuery))
        {
            _choices.Add((note, rawQuery));
        }
        var query = rawQuery.Trim();
        var compare = System.Globalization.CultureInfo.CurrentCulture.CompareInfo;
        if (query.Length > 0 && Create is not null && !_choices.Any(choice => compare.Compare(NoteOperations.AppleTitle(choice.Note!.Path, choice.Note.Content), query, System.Globalization.CompareOptions.IgnoreCase) == 0))
        {
            _choices.Add((null, query));
        }
        _index = 0;
        _empty.Visibility = _choices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Render();
    }

    private void Open(FrameworkElement anchor, Windows.Foundation.Rect rect, bool manual)
    {
        var origin = anchor.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(rect.Left, rect.Bottom + 4));
        _popup.IsLightDismissEnabled = manual;
        _popup.XamlRoot = anchor.XamlRoot;
        _popup.HorizontalOffset = origin.X;
        _popup.VerticalOffset = origin.Y;
        _popup.IsOpen = true;
    }

    public void Close()
    {
        _box = null;
        _insert = null;
        _dismissed = null;
        _popup.IsOpen = false;
    }

    /// <summary>Closes "@"/"[[" suggestions but not the link picker, whose
    /// search field takes focus from the block (BlockRow.EndEdit).</summary>
    public void CloseSuggestions()
    {
        if (_insert is null) Close();
    }

    /// <summary>Handles a key while open; returns true when consumed.</summary>
    public bool Key(VirtualKey key)
    {
        if (!IsOpen) return false;
        switch (key)
        {
            case VirtualKey.Down:
                if (_choices.Count == 0) return true;
                _index = (_index + 1) % _choices.Count;
                Render();
                return true;
            case VirtualKey.Up:
                if (_choices.Count == 0) return true;
                _index = (_index - 1 + _choices.Count) % _choices.Count;
                Render();
                return true;
            case VirtualKey.Enter:
            case VirtualKey.Tab:
                if (_choices.Count == 0)
                {
                    Dismiss();
                    return true;
                }
                _ = ChooseAsync(_index);
                return true;
            case VirtualKey.Escape:
                Dismiss();
                return true;
            default:
                return false;
        }
    }

    private void Dismiss()
    {
        var dismissed = _dismissed;
        Close();
        dismissed?.Invoke();
    }

    private void Render()
    {
        var dark = EditorStyle.Dark;
        if (_popup.Child is Border border)
        {
            border.Background = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(255, 0x2B, 0x2B, 0x2B) : Windows.UI.Color.FromArgb(255, 0xF9, 0xF9, 0xF9));
            border.BorderBrush = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF) : Windows.UI.Color.FromArgb(0x30, 0, 0, 0));
            border.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        }
        _list.Children.Clear();
        for (var i = 0; i < _choices.Count; i++)
        {
            var (note, query) = _choices[i];
            var title = note is null ? $"Create “{query}”" : NoteOperations.AppleTitle(note.Path, note.Content);
            var row = new StackPanel { Padding = new Thickness(10, 6, 10, 6), Spacing = 1 };
            row.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = note is null ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal });
            if (note is not null)
            {
                row.Children.Add(new TextBlock { Text = note.Path, FontSize = 11, Opacity = 0.65, TextTrimming = TextTrimming.CharacterEllipsis });
            }
            var item = new Border { Child = row, CornerRadius = new CornerRadius(4) };
            if (i == _index)
            {
                item.Background = EditorStyle.Override("AccentFillColorDefaultBrush") is SolidColorBrush accent
                    ? new SolidColorBrush(Windows.UI.Color.FromArgb(0x50, accent.Color.R, accent.Color.G, accent.Color.B))
                    : null;
            }
            var choice = i;
            item.Tapped += async (_, e) =>
            {
                e.Handled = true;
                await ChooseAsync(choice);
            };
            _list.Children.Add(item);
        }
    }

    private async Task ChooseAsync(int index)
    {
        if (index < 0 || index >= _choices.Count) return;
        var box = _box;
        var start = _start;
        var insert = _insert;
        var dismissed = _dismissed;
        var (note, query) = _choices[index];
        _choosing = true;
        try
        {
            Close();
        }
        finally
        {
            _choosing = false;
        }
        if (note is null && Create is not null)
        {
            note = await Create(query);
        }
        if (note is null)
        {
            dismissed?.Invoke();
            return;
        }
        var link = NoteOperations.LinkMarkdown(note);
        if (insert is not null)
        {
            insert(link);
            return;
        }
        if (box is null) return;
        var caret = box.SelectionStart;
        if (start > box.Text.Length || caret < start) return;
        box.Text = box.Text.Remove(start, caret - start).Insert(start, link);
        box.Select(start + link.Length, 0);
    }
}
