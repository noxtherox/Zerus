using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>
/// Whole-note source mode (MacWorkspace <c>sourceMode</c>, MacWorkspaceView's
/// status-bar "Rich text / Source" button and "Markdown source" banner): the
/// note's Markdown in one plain text editor. Edits go straight to the
/// document (saved and drafted like rich edits) and are one undo step for
/// the rich editor. A note opens in rich text (MacMarkdown.requiresSource is
/// false for every note: rich text is the default, source an explicit choice).
/// External notes (<see cref="FullSource"/>) edit the full file, frontmatter
/// included: "Edit full source" / "Show rich text".
/// </summary>
public sealed partial class NoteEditor
{
    private readonly TextBox _source = new()
    {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        IsSpellCheckEnabled = false,
        BorderThickness = new Thickness(0),
        Padding = new Thickness(46, 20, 46, 200),
        Visibility = Visibility.Collapsed,
        FontFamily = new FontFamily("Cascadia Mono, Consolas"),
        FontSize = 13.5,
    };

    private readonly Grid _sourceBanner = new() { Visibility = Visibility.Collapsed, Padding = new Thickness(12, 6, 12, 6), ColumnSpacing = 8 };
    private readonly Button _modeButton = new() { Padding = new Thickness(10, 2, 10, 2), MinHeight = 0, FontSize = 12 };
    private readonly TextBlock _modeLabel = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private bool _sourceMode;
    private bool _settingSource;
    private bool _sourceRecorded;

    /// <summary>Source mode edits the whole file, frontmatter included (external notes).</summary>
    public bool FullSource
    {
        get => _fullSource;
        set
        {
            _fullSource = value;
            UpdateModeLabels();
        }
    }

    private bool _fullSource;

    /// <summary>Whether the note shows as Markdown source.</summary>
    public bool SourceMode
    {
        get => _sourceMode;
        set => SetSourceMode(value);
    }

    /// <summary>Raised after source mode turns on or off.</summary>
    public event EventHandler<bool>? SourceModeChanged;

    private void InitializeSource(Grid root)
    {
        // Rows: toolbar, source banner, the note, status bar.
        root.RowDefinitions.Clear();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_scroller, 2);

        var secondary = BlockRow.Brush("TextFillColorSecondaryBrush");
        _sourceBanner.Background = BlockRow.Brush("SubtleFillColorSecondaryBrush");
        _sourceBanner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _sourceBanner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _sourceBanner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _sourceBanner.Children.Add(new FontIcon { Glyph = "", FontSize = 12, Foreground = secondary });
        var title = new TextBlock { Text = "Markdown source", FontSize = 12, Foreground = secondary, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(title, 1);
        _sourceBanner.Children.Add(title);
        var back = new HyperlinkButton { Content = "Rich text", Padding = new Thickness(6, 0, 6, 0), FontSize = 12 };
        back.Click += (_, _) => SourceMode = false;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(back, "Show rich text");
        Grid.SetColumn(back, 2);
        _sourceBanner.Children.Add(back);
        Grid.SetRow(_sourceBanner, 1);
        root.Children.Add(_sourceBanner);

        foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused" })
        {
            _source.Resources[key] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
        _source.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_source, "Markdown source");
        _source.TextChanged += (_, _) => OnSourceChanged();
        Grid.SetRow(_source, 2);
        root.Children.Add(_source);

        // Status bar (MacWorkspaceView's): what the editor shows, and the toggle.
        var status = new Grid { Padding = new Thickness(16, 3, 10, 3), ColumnSpacing = 8, BorderBrush = BlockRow.Brush("DividerStrokeColorDefaultBrush"), BorderThickness = new Thickness(0, 1, 0, 0) };
        status.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        status.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _modeLabel.Foreground = BlockRow.Brush("TextFillColorTertiaryBrush");
        status.Children.Add(_modeLabel);
        _modeButton.Click += (_, _) => SourceMode = !SourceMode;
        Grid.SetColumn(_modeButton, 1);
        status.Children.Add(_modeButton);
        Grid.SetRow(status, 3);
        root.Children.Add(status);
        UpdateModeLabels();
    }

    private void UpdateModeLabels()
    {
        if (FullSource)
        {
            _modeButton.Content = _sourceMode ? "Show rich text" : "Edit full source";
            _modeLabel.Text = _sourceMode ? "Full Markdown source" : "Rich text · frontmatter preserved";
        }
        else
        {
            _modeButton.Content = _sourceMode ? "Source" : "Rich text";
            _modeLabel.Text = string.Empty;
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_modeButton, FullSource
            ? (string)_modeButton.Content
            : _sourceMode ? "Source mode, switch to rich text" : "Rich text, switch to source");
        ToolTipService.SetToolTip(_modeButton, _sourceMode ? "Showing Markdown source. Click for rich text." : "Showing rich text. Click for Markdown source.");
    }

    private void SetSourceMode(bool on)
    {
        if (on == _sourceMode) return;
        if (_session is null && on) return;
        if (on)
        {
            // Finish block edits so the document holds every keystroke.
            foreach (var row in _rows.Children.OfType<BlockRow>()) row.EndEdit();
            ClearSelection();
            _preview.Hide();
            Completion.Close();
        }
        _sourceMode = on;
        _sourceRecorded = false;
        _sourceBanner.Visibility = on && !FullSource ? Visibility.Visible : Visibility.Collapsed;
        _source.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _scroller.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        // Formatting commands act on blocks; source is edited as text.
        _toolbar.IsHitTestVisible = !on;
        _toolbar.Opacity = on ? 0.4 : 1;
        if (on)
        {
            SetSourceText(FullSource ? Document.Serialize() : Document.Body);
            _source.Focus(FocusState.Programmatic);
        }
        else if (_session is not null)
        {
            Sync();
            if (Blocks.Count > 0) RowAt(0)?.BeginEdit(0);
        }
        UpdateModeLabels();
        SourceModeChanged?.Invoke(this, on);
    }

    private void SetSourceText(string text)
    {
        _settingSource = true;
        try
        {
            _source.Text = text;
            _source.Select(0, 0);
        }
        finally
        {
            _settingSource = false;
        }
    }

    private void OnSourceChanged()
    {
        if (_settingSource || !_sourceMode || _session is not { } session) return;
        // TextBox lines end in CR; the note keeps its own line ending.
        var text = _source.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (Document.Newline != "\n") text = text.Replace("\n", Document.Newline, StringComparison.Ordinal);
        var current = FullSource ? Document.Serialize() : Document.Body;
        if (string.Equals(text, current, StringComparison.Ordinal)) return;
        if (!_sourceRecorded)
        {
            // The whole source session is one step for the rich editor's undo.
            Document.RecordChange(ChangeKind.Structure, new CaretTarget(0, 0), DateTimeOffset.UtcNow);
            _sourceRecorded = true;
        }
        Document.SetSource(text, FullSource);
        session.MarkChanged();
    }

    /// <summary>A note opens in rich text; reloading keeps the mode with fresh text.</summary>
    private void ResetSourceMode(bool keep)
    {
        if (!_sourceMode) return;
        if (keep && _session is not null)
        {
            _sourceRecorded = false;
            SetSourceText(FullSource ? Document.Serialize() : Document.Body);
            return;
        }
        _sourceMode = false;
        _sourceBanner.Visibility = Visibility.Collapsed;
        _source.Visibility = Visibility.Collapsed;
        _scroller.Visibility = Visibility.Visible;
        _toolbar.IsHitTestVisible = true;
        _toolbar.Opacity = 1;
        UpdateModeLabels();
        SourceModeChanged?.Invoke(this, false);
    }
}
