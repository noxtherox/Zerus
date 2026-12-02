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
/// </summary>
internal sealed class LinkCompletion
{
    private readonly Popup _popup = new() { IsLightDismissEnabled = false, ShouldConstrainToRootBounds = false };
    private readonly StackPanel _list = new() { Spacing = 0 };
    private readonly List<(ScannedNote? Note, string Query)> _choices = [];
    private int _index;
    private EditBox? _box;
    private int _start;
    // Manual picker (toolbar › Note Link Suggestions): the selection it replaces.
    private int? _end;
    private string? _baseline;

    public LinkCompletion()
    {
        _popup.Child = new Border
        {
            Child = _list,
            Padding = new Thickness(4),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            MinWidth = 260,
            MaxWidth = 420,
        };
    }

    /// <summary>All notes of the open vault (set by the window).</summary>
    public Func<IReadOnlyList<ScannedNote>>? Notes { get; set; }

    /// <summary>Creates (or finds) a note with a title; returns it.</summary>
    public Func<string, Task<ScannedNote?>>? Create { get; set; }

    public bool IsOpen => _popup.IsOpen;

    /// <summary>Re-evaluates the trigger after the text changed.</summary>
    public void Update(EditBox box)
    {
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
        _end = null;
        _baseline = null;
        Show(box, trigger.Query, caret);
    }

    /// <summary>
    /// The link picker (MacMarkdown showNoteLinks(automatic: false)): suggestions
    /// for the selected text, shown whether or not the "@"/"[[" shortcuts are on;
    /// choosing replaces the selection with the note link.
    /// </summary>
    public void ShowManual(EditBox box)
    {
        if (Notes is null) return;
        _box = box;
        _start = box.SelectionStart;
        _end = box.SelectionStart + box.SelectionLength;
        _baseline = box.Text;
        var query = box.SelectionLength > 0 ? box.SelectedText.Replace('\r', ' ') : string.Empty;
        Show(box, query, _end.Value);
    }

    private void Show(EditBox box, string rawQuery, int caret)
    {
        var notes = Notes!();
        _choices.Clear();
        foreach (var note in NoteOperations.LinkCandidates(notes, rawQuery))
        {
            _choices.Add((note, rawQuery));
        }
        var query = rawQuery.Trim();
        var compare = System.Globalization.CultureInfo.CurrentCulture.CompareInfo;
        if (query.Length > 0 && Create is not null && !_choices.Any(choice => compare.Compare(NoteOperations.AppleTitle(choice.Note!.Path, choice.Note.Content), query, System.Globalization.CompareOptions.IgnoreCase) == 0))
        {
            _choices.Add((null, query));
        }
        if (_choices.Count == 0)
        {
            Close();
            return;
        }
        _index = 0;
        Render();
        var rect = box.GetRectFromCharacterIndex(Math.Max(0, Math.Min(caret, box.Text.Length) - 1), trailingEdge: true);
        var origin = box.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(rect.Left, rect.Bottom + 4));
        _popup.XamlRoot = box.XamlRoot;
        _popup.HorizontalOffset = origin.X;
        _popup.VerticalOffset = origin.Y;
        _popup.IsOpen = true;
    }

    public void Close()
    {
        _popup.IsOpen = false;
        _box = null;
        _end = null;
        _baseline = null;
    }

    /// <summary>Handles a key while open; returns true when consumed.</summary>
    public bool Key(VirtualKey key)
    {
        if (!IsOpen) return false;
        switch (key)
        {
            case VirtualKey.Down:
                _index = (_index + 1) % _choices.Count;
                Render();
                return true;
            case VirtualKey.Up:
                _index = (_index - 1 + _choices.Count) % _choices.Count;
                Render();
                return true;
            case VirtualKey.Enter:
            case VirtualKey.Tab:
                _ = ChooseAsync(_index);
                return true;
            case VirtualKey.Escape:
                Close();
                return true;
            default:
                return false;
        }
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
        if (_box is not { } box || index < 0 || index >= _choices.Count) return;
        var start = _start;
        var end = _end;
        var baseline = _baseline;
        var (note, query) = _choices[index];
        Close();
        if (note is null && Create is not null)
        {
            note = await Create(query);
        }
        if (note is null) return;
        if (end is { } manualEnd)
        {
            // The picker replaces the selection it was opened on, unless the text changed.
            if (!string.Equals(box.Text, baseline, StringComparison.Ordinal) || manualEnd > box.Text.Length) return;
            var inserted = NoteOperations.LinkMarkdown(note);
            box.Text = box.Text.Remove(start, manualEnd - start).Insert(start, inserted);
            box.Select(start + inserted.Length, 0);
            return;
        }
        var caret = box.SelectionStart;
        if (start > box.Text.Length || caret < start) return;
        var link = NoteOperations.LinkMarkdown(note);
        box.Text = box.Text.Remove(start, caret - start).Insert(start, link);
        box.Select(start + link.Length, 0);
    }
}
