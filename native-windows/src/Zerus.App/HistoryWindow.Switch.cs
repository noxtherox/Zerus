using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.Core.History;

namespace Zerus.App;

/// <summary>
/// The Mac's "Saved versions" switch (MacRecoveryView browser): Revisions or
/// Automatic history, each listing only its own versions, with Refresh and
/// the unavailable reason of the chosen kind (and, quieter, of the other).
/// Switching selects the newest automatic version or the current revision.
/// </summary>
internal sealed partial class HistoryWindow
{
    private readonly RadioButton _revisionsMode = new() { Content = "Revisions", GroupName = "SavedVersions", MinWidth = 0 };
    private readonly RadioButton _historyMode = new() { Content = "Automatic history", GroupName = "SavedVersions", MinWidth = 0 };
    private readonly TextBlock _modeIssue = new() { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Visibility = Visibility.Collapsed };
    private readonly TextBlock _otherIssue = new() { TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = 0.7, Visibility = Visibility.Collapsed };

    /// <summary>Null until the first load picks the kind that has versions.</summary>
    private bool? _automatic;
    private bool _switching;
    private StackPanel? _revisionActions;

    private StackPanel BuildSwitch(string notePath)
    {
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_revisionsMode, "Revisions");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_historyMode, "Automatic history");
        _modeIssue.Style = _otherIssue.Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"];
        _modeIssue.Foreground = Editor.BlockRow.Brush("SystemFillColorCautionBrush");
        _revisionsMode.Checked += (_, _) => SwitchMode(automatic: false);
        _historyMode.Checked += (_, _) => SwitchMode(automatic: true);
        var refresh = new Button { Content = "Refresh" };
        refresh.Click += async (_, _) => await LoadAsync();
        // The two choices fill the list column; the note path and Refresh sit below.
        var modes = new Grid { ColumnSpacing = 4 };
        modes.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        modes.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(modes, "Saved versions");
        modes.Children.Add(_revisionsMode);
        Grid.SetColumn(_historyMode, 1);
        modes.Children.Add(_historyMode);
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var path = new TextBlock { Text = notePath, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(path);
        Grid.SetColumn(refresh, 1);
        row.Children.Add(refresh);
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(modes);
        panel.Children.Add(row);
        panel.Children.Add(_modeIssue);
        panel.Children.Add(_otherIssue);
        return panel;
    }

    private void SwitchMode(bool automatic)
    {
        if (_switching || _automatic == automatic) return;
        _automatic = automatic;
        _notice.Text = string.Empty;
        // A switch selects the newest automatic version or the current revision.
        _ = LoadAsync(keepSelection: false);
    }

    /// <summary>Picks the first kind on the first load (automatic history when
    /// it has versions, as from the Mac's note menu), then shows its issues.</summary>
    private List<HistoryEntry> ModeEntries(HistoryListing listing)
    {
        _automatic ??= listing.Versions.Count > 0 || listing.Revisions.Count == 0;
        _switching = true;
        (_automatic == true ? _historyMode : _revisionsMode).IsChecked = true;
        _switching = false;
        var automatic = _automatic == true;
        // Revision actions belong to the Revisions list; the history footer follows the selected version.
        if (_revisionActions is not null) _revisionActions.Visibility = automatic ? Visibility.Collapsed : Visibility.Visible;
        var own = automatic
            ? listing.Problems.Concat(new[] { listing.HistoryIssue }.OfType<string>()).ToList()
            : new[] { listing.RevisionIssue }.OfType<string>().ToList();
        _modeIssue.Text = string.Join("\n", own);
        _modeIssue.Visibility = own.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var other = automatic ? listing.RevisionIssue : listing.HistoryIssue;
        _otherIssue.Text = other is null ? string.Empty : (automatic ? "Revisions are unavailable: " : "Automatic history is unavailable: ") + other;
        _otherIssue.Visibility = other is null ? Visibility.Collapsed : Visibility.Visible;
        return (automatic ? listing.Versions : listing.Revisions).ToList();
    }

    /// <summary>The default selection of the shown kind.</summary>
    private int DefaultIndex() =>
        _automatic == true ? 0 : Math.Max(0, _list.Items.Cast<ListViewItem>().ToList().FindIndex(item => (item.Tag as HistoryEntry)?.Current == true));
}
