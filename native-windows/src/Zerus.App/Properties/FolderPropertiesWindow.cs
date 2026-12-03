using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zerus.App.Models;
using Zerus.Core;
using Zerus.Core.Properties;

namespace Zerus.App.Properties;

/// <summary>
/// "Folder properties…" (macOS MacSchemaEditor + MacSchemaReviewView,
/// native-macos/Sources/MacPropertyViews.swift and MacSchemaMaintenance.swift):
/// the definitions a folder declares in <c>.zerus/properties.json</c>, an
/// editor for adding, changing, renaming, converting and removing one, and a
/// review of every definition and note value change before it is applied.
/// Child folders that define the same name keep their override.
/// </summary>
internal sealed partial class FolderPropertiesWindow : Window
{
    private static readonly PropertyType[] Kinds = [PropertyType.Text, PropertyType.Url, PropertyType.Number, PropertyType.Date, PropertyType.Checkbox, PropertyType.List, PropertyType.Relation];
    private static readonly Dictionary<string, FolderPropertiesWindow> Open = new(StringComparer.OrdinalIgnoreCase);

    private readonly string _root;
    private readonly string _owner;
    private readonly StackPanel _definitionList = new() { Spacing = 2 };
    private readonly Button _newDefinition = new() { Content = "New definition" };
    private readonly TextBox _name = new() { Header = "Name" };
    private readonly ComboBox _kind = new() { Header = "Type", MinWidth = 200 };
    private readonly StackPanel _listFields = new() { Spacing = 6 };
    private readonly StackPanel _choices = new() { Spacing = 4 };
    private readonly CheckBox _multipleChoices = new() { Content = "Multiple choices" };
    private readonly StackPanel _relationFields = new() { Spacing = 6 };
    private readonly TextBox _target = new() { Header = "Target folder (empty for any)" };
    private readonly CheckBox _multipleNotes = new() { Content = "Multiple notes" };
    private readonly CheckBox _hidden = new() { Content = "Hide this relation" };
    private readonly CheckBox _inverseHidden = new() { Content = "Hide inverse relation" };
    private readonly TextBlock _unsupported = PropertiesUi.Caption("This definition uses an unsupported type and is preserved without changes.");
    private readonly TextBlock _issue = PropertiesUi.Issue();
    private readonly Button _reload = new() { Content = "Reload definitions" };
    private readonly Button _reviewRemoval = new() { Content = "Review removal…" };
    private readonly Button _review = new() { Content = "Review changes", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
    private readonly ProgressRing _busy = new() { IsActive = false, Width = 18, Height = 18 };
    private readonly Grid _editor = new() { RowSpacing = 12 };
    private readonly Grid _reviewView = new() { RowSpacing = 12, Visibility = Visibility.Collapsed };
    private SchemaSnapshot? _snapshot;
    private List<FolderProperty> _definitions = [];
    private string? _selectedName;
    private bool _unsupportedKind;
    private SchemaReview? _pending;

    private FolderPropertiesWindow(string root, string owner)
    {
        _root = root;
        _owner = owner;
        Title = "Folder properties · " + AppleLabel(owner);
        SystemBackdrop = new MicaBackdrop();
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(760 * scale), (int)(640 * scale)));
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Zerus.ico"));

        foreach (var kind in Kinds) _kind.Items.Add(new ComboBoxItem { Content = FolderProperty.TypeLabel(kind), Tag = kind });
        _kind.SelectionChanged += (_, _) => ShowKindFields();
        _newDefinition.Click += (_, _) => Select(null);
        _reload.Click += async (_, _) => await ReloadAsync(_selectedName);
        _review.Click += async (_, _) => await PrepareAsync(removing: false);
        _reviewRemoval.Click += async (_, _) => await PrepareAsync(removing: true);
        _name.TextChanged += (_, _) => UpdateButtons();
        AutomationProperties.SetName(_definitionList, "Definitions");

        var addChoice = new Button { Content = "Add choice" };
        addChoice.Click += (_, _) => AddChoice(string.Empty);
        _listFields.Children.Add(new TextBlock { Text = "Choices", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
        _listFields.Children.Add(_choices);
        _listFields.Children.Add(addChoice);
        _listFields.Children.Add(PropertiesUi.Caption("Each row is one choice. Commas stay part of its name."));
        _listFields.Children.Add(_multipleChoices);
        _relationFields.Children.Add(_target);
        _relationFields.Children.Add(_multipleNotes);
        _relationFields.Children.Add(_hidden);
        _relationFields.Children.Add(_inverseHidden);

        var form = new StackPanel { Spacing = 10, Padding = new Thickness(4, 0, 12, 0) };
        form.Children.Add(_name);
        form.Children.Add(_kind);
        form.Children.Add(_listFields);
        form.Children.Add(_relationFields);
        form.Children.Add(_unsupported);

        var left = new Grid { RowSpacing = 8, Width = 230 };
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.Children.Add(new ScrollViewer
        {
            Content = _definitionList,
            Padding = new Thickness(6),
            CornerRadius = new CornerRadius(8),
            Background = PropertiesUi.Theme("CardBackgroundFillColorDefaultBrush"),
        });
        Grid.SetRow(_newDefinition, 1);
        left.Children.Add(_newDefinition);

        var body = new Grid { ColumnSpacing = 20 };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.Children.Add(left);
        var formScroller = new ScrollViewer { Content = form };
        Grid.SetColumn(formScroller, 1);
        body.Children.Add(formScroller);

        var buttons = new Grid { ColumnSpacing = 8 };
        foreach (var width in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        buttons.Children.Add(_reload);
        Grid.SetColumn(_reviewRemoval, 1);
        buttons.Children.Add(_reviewRemoval);
        Grid.SetColumn(_busy, 3);
        buttons.Children.Add(_busy);
        Grid.SetColumn(_review, 4);
        buttons.Children.Add(_review);

        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            _editor.RowDefinitions.Add(new RowDefinition { Height = height });
        _editor.Children.Add(new TextBlock { Text = "Folder properties · " + AppleLabel(owner), Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        var intro = PropertiesUi.Caption("Review changes to definitions and note values before applying. Inherited child overrides and unknown settings are preserved.");
        Grid.SetRow(intro, 1);
        _editor.Children.Add(intro);
        Grid.SetRow(body, 2);
        _editor.Children.Add(body);
        Grid.SetRow(_issue, 3);
        _editor.Children.Add(_issue);
        Grid.SetRow(buttons, 4);
        _editor.Children.Add(buttons);

        var host = new Grid { Padding = new Thickness(24) };
        host.Children.Add(_editor);
        host.Children.Add(_reviewView);
        host.RequestedTheme = AppSettings.Current.Appearance switch { "light" => ElementTheme.Light, "dark" => ElementTheme.Dark, _ => ElementTheme.Default };
        Content = host;
        InterfaceScale.Track(this);
        Closed += (_, _) => Open.Remove(Key(_root, _owner));
        Select(null);
        _ = ReloadAsync(null);
    }

    private static string Key(string root, string owner) => root + "\n" + owner;

    private static string AppleLabel(string owner) => owner.Length == 0 ? "Vault root" : owner;

    /// <summary>Opens (or brings forward) the editor for <paramref name="owner"/>.</summary>
    public static FolderPropertiesWindow Show(string root, string owner)
    {
        if (!Open.TryGetValue(Key(root, owner), out var window))
        {
            window = new FolderPropertiesWindow(root, owner);
            Open[Key(root, owner)] = window;
        }
        if (App.Automation) window.AppWindow.Show(activateWindow: false);
        else window.Activate();
        return window;
    }

    private void SetBusy(bool busy)
    {
        _busy.IsActive = busy;
        _editor.IsHitTestVisible = !busy;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var ready = _snapshot is not null && !_busy.IsActive;
        _review.IsEnabled = ready && _name.Text.Length > 0 && !_unsupportedKind;
        _reviewRemoval.Visibility = _selectedName is null ? Visibility.Collapsed : Visibility.Visible;
        _reviewRemoval.IsEnabled = ready && !_unsupportedKind;
        _newDefinition.IsEnabled = _snapshot is not null;
    }

    /// <summary>Saves open notes, then reads the definitions again.</summary>
    private async Task ReloadAsync(string? selecting)
    {
        SetBusy(true);
        _issue.Text = string.Empty;
        try
        {
            if (!await PropertiesUi.SaveAllAsync(_root))
            {
                throw new NoteOperationException("Save open changes before loading folder properties.");
            }
            var fresh = await Task.Run(() => SchemaSnapshot.Load(_root));
            var values = fresh.Definitions(_owner);
            if (values.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != values.Count)
            {
                throw new NoteOperationException("This folder has duplicate definition names. Resolve them before editing properties.");
            }
            _snapshot = fresh;
            _definitions = values;
            Select(selecting is null ? null : values.Find(item => item.Name.Equals(selecting, StringComparison.OrdinalIgnoreCase)));
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException or VaultException or System.Text.Json.JsonException)
        {
            _snapshot = null;
            _definitions = [];
            _issue.Text = error.Message;
        }
        finally
        {
            RenderDefinitions();
            SetBusy(false);
        }
    }

    private void RenderDefinitions()
    {
        _definitionList.Children.Clear();
        if (_definitions.Count == 0)
        {
            _definitionList.Children.Add(PropertiesUi.Caption("No definitions in this folder yet."));
        }
        foreach (var definition in _definitions)
        {
            var label = new StackPanel { Spacing = 2 };
            label.Children.Add(new TextBlock
            {
                Text = definition.Name,
                FontWeight = definition.Name == _selectedName ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            label.Children.Add(PropertiesUi.Caption(definition.Label));
            var button = new Button
            {
                Content = label,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = definition.Name == _selectedName ? PropertiesUi.Theme("SubtleFillColorSecondaryBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(10, 6, 10, 6),
            };
            AutomationProperties.SetName(button, definition.Name + " · " + definition.Label);
            var selected = definition;
            button.Click += (_, _) => Select(selected);
            _definitionList.Children.Add(button);
        }
    }

    /// <summary>Fills the form (<c>MacSchemaForm.init</c>).</summary>
    private void Select(FolderProperty? definition)
    {
        _selectedName = definition?.Name;
        _issue.Text = string.Empty;
        _name.Text = definition?.Name ?? string.Empty;
        _unsupportedKind = definition?.Type == PropertyType.Unsupported;
        var index = Array.IndexOf(Kinds, definition?.Type ?? PropertyType.Text);
        _kind.SelectedIndex = Math.Max(0, index);
        _choices.Children.Clear();
        foreach (var choice in definition is { Choices.Count: > 0 } ? definition.Choices : (string[])[string.Empty]) AddChoice(choice);
        var multiple = definition is null ? false : definition.Type == PropertyType.Relation ? definition.RelationMultiple : definition.Multiple;
        _multipleChoices.IsChecked = multiple;
        _multipleNotes.IsChecked = multiple;
        _target.Text = definition?.RelationTypeKey ?? string.Empty;
        _hidden.IsChecked = definition?.Hidden == true;
        _inverseHidden.IsChecked = definition?.RelationInverseHidden == true;
        _name.IsEnabled = _kind.IsEnabled = !_unsupportedKind;
        _unsupported.Visibility = _unsupportedKind ? Visibility.Visible : Visibility.Collapsed;
        ShowKindFields();
        RenderDefinitions();
        UpdateButtons();
    }

    private PropertyType CurrentKind => (_kind.SelectedItem as ComboBoxItem)?.Tag is PropertyType kind ? kind : PropertyType.Text;

    private void ShowKindFields()
    {
        _listFields.Visibility = !_unsupportedKind && CurrentKind == PropertyType.List ? Visibility.Visible : Visibility.Collapsed;
        _relationFields.Visibility = !_unsupportedKind && CurrentKind == PropertyType.Relation ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddChoice(string value)
    {
        var row = new Grid { ColumnSpacing = 6 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var box = new TextBox { Text = value, PlaceholderText = "Choice" };
        AutomationProperties.SetName(box, "Choice");
        var remove = new Button { Content = new FontIcon { Glyph = "", FontSize = 12 }, Padding = new Thickness(8, 6, 8, 6) };
        AutomationProperties.SetName(remove, "Remove choice");
        remove.Click += (_, _) => _choices.Children.Remove(row);
        Grid.SetColumn(remove, 1);
        row.Children.Add(box);
        row.Children.Add(remove);
        _choices.Children.Add(row);
    }

    private FolderProperty FormDefinition()
    {
        var kind = CurrentKind;
        var choices = _choices.Children.OfType<Grid>().Select(row => row.Children.OfType<TextBox>().First().Text).ToList();
        var multiple = kind == PropertyType.Relation ? _multipleNotes.IsChecked == true : _multipleChoices.IsChecked == true;
        return FolderProperty.FromForm(_owner, _name.Text, kind, choices, multiple, _target.Text, _hidden.IsChecked == true, _inverseHidden.IsChecked == true);
    }

    private async Task PrepareAsync(bool removing)
    {
        if (_snapshot is not { } snapshot) return;
        SetBusy(true);
        _issue.Text = string.Empty;
        try
        {
            var definition = removing ? null : FormDefinition();
            var original = _selectedName;
            var review = await Task.Run(() => SchemaMaintenance.Prepare(snapshot, _owner, original, definition));
            ShowReview(review);
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _issue.Text = error.Message;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void ShowReview(SchemaReview review)
    {
        _pending = review;
        _reviewView.Children.Clear();
        _reviewView.RowDefinitions.Clear();
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            _reviewView.RowDefinitions.Add(new RowDefinition { Height = height });
        _reviewView.Children.Add(new TextBlock { Text = review.Title, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        var intro = PropertiesUi.Caption(review.Removing
            ? "Review the definition and stored values that will be removed. Paired relations are updated together; an inherited definition can keep a value in place."
            : "Review folder definitions and note values before applying. Paired relations are updated together.");
        Grid.SetRow(intro, 1);
        _reviewView.Children.Add(intro);
        var scroller = new ScrollViewer { Content = PropertiesUi.ReviewPanel(review, "No definition changes.", "Notes with value changes"), Padding = new Thickness(0, 0, 12, 0) };
        Grid.SetRow(scroller, 2);
        _reviewView.Children.Add(scroller);
        var issue = PropertiesUi.Issue();
        Grid.SetRow(issue, 3);
        _reviewView.Children.Add(issue);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Cancel" };
        var apply = new Button
        {
            Content = review.Removing ? "Remove reviewed property" : "Apply reviewed changes",
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            IsEnabled = review.HasChanges,
        };
        cancel.Click += (_, _) => CloseReview();
        apply.Click += async (_, _) =>
        {
            apply.IsEnabled = cancel.IsEnabled = false;
            issue.Text = string.Empty;
            try
            {
                if (!await PropertiesUi.SaveAllAsync(_root))
                {
                    throw new NoteOperationException("Save or resolve open drafts and finish other vault changes before applying these changes.");
                }
                // MacRelationRepair applyMacSchemaMaintenance: a retained draft refuses the change.
                var drafts = Recovery.NoteDraftQueue.Store;
                await Task.Run(() =>
                {
                    Recovery.NoteDraftQueue.Flush();
                    SchemaMaintenance.Apply(review, drafts);
                });
                await PropertiesUi.ChangedAsync(_root);
                CloseReview();
                await ReloadAsync(review.Definition?.Name);
            }
            catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException or VaultException)
            {
                issue.Text = error.Message;
                apply.IsEnabled = cancel.IsEnabled = true;
            }
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(apply);
        Grid.SetRow(buttons, 4);
        _reviewView.Children.Add(buttons);
        _editor.Visibility = Visibility.Collapsed;
        _reviewView.Visibility = Visibility.Visible;
    }

    private void CloseReview()
    {
        _pending = null;
        _reviewView.Visibility = Visibility.Collapsed;
        _editor.Visibility = Visibility.Visible;
    }

    /// <summary>UI tests: fill the form and open its review without input.</summary>
    internal async Task TestReviewAsync(string? select, string name, PropertyType kind, string[] choices, bool multiple, string target)
    {
        while (_busy.IsActive || (_snapshot is null && _issue.Text.Length == 0)) await Task.Delay(50);
        Select(select is null ? null : _definitions.Find(item => item.Name == select));
        _name.Text = name;
        _kind.SelectedIndex = Array.IndexOf(Kinds, kind);
        _choices.Children.Clear();
        foreach (var choice in choices) AddChoice(choice);
        _multipleChoices.IsChecked = _multipleNotes.IsChecked = multiple;
        _target.Text = target;
        await PrepareAsync(removing: false);
    }

    internal bool Reviewing => _pending is not null;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
