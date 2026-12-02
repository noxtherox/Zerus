using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Zerus.App.Models;
using Zerus.Core;

namespace Zerus.App;

/// <summary>
/// The inspector (macOS ⌥⌘I, MacPropertiesPane): Properties, Outline and
/// Backlinks for the open note. Property editing and the Revisions and
/// Attachments sections are not ported yet.
/// </summary>
public sealed partial class MainWindow
{
    private readonly Backlinks _backlinks = new();

    private void InitializeInspector()
    {
        if (Content is UIElement root)
        {
            var accelerator = new KeyboardAccelerator { Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, Key = VirtualKey.I };
            accelerator.Invoked += (_, args) =>
            {
                // Left Alt only: AltGr is reported as Ctrl+Alt.
                if (global::Zerus.App.Editor.BlockRow.IsDown(VirtualKey.RightMenu)) return;
                args.Handled = true;
                ToggleInspector();
            };
            root.KeyboardAccelerators.Add(accelerator);
        }
        ShowInspector(AppSettings.Current.InspectorOpen);
    }

    private void InspectorButton_Click(object sender, RoutedEventArgs e) => ShowInspector(InspectorButton.IsChecked == true, save: true);

    private void ToggleInspector() => ShowInspector(InspectorPane.Visibility != Visibility.Visible, save: true);

    private void ShowInspector(bool open, bool save = false)
    {
        InspectorPane.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        InspectorColumn.Width = open ? new GridLength(300) : new GridLength(0);
        InspectorButton.IsChecked = open;
        ApplyWorkspaceLayout();
        if (save)
        {
            AppSettings.Current.InspectorOpen = open;
            AppSettings.Current.Save();
        }
        RefreshInspector();
    }

    /// <summary>Rebuilds the inspector for the open note (cheap; called after
    /// opening, saving and outside changes).</summary>
    private void RefreshInspector()
    {
        if (InspectorPane.Visibility != Visibility.Visible)
        {
            return;
        }
        InspectorContent.Children.Clear();
        if (_session is not { } session || _library is not { } library)
        {
            InspectorContent.Children.Add(Muted("No note selected"));
            return;
        }
        var content = session.Document.Serialize();

        Section("Properties");
        List<PropertyDefinition> definitions;
        try
        {
            definitions = PropertyEditing.Definitions(library.Root, session.RelativePath);
        }
        catch (Exception error) when (error is NoteOperationException or System.Text.Json.JsonException or IOException)
        {
            definitions = [];
            InspectorContent.Children.Add(Muted(error.Message));
        }
        var fields = PropertyEditing.Fields(definitions, content);
        if (fields.Count == 0)
        {
            InspectorContent.Children.Add(Muted("No properties"));
        }
        foreach (var field in fields)
        {
            var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(4, 3, 4, 3), CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new TextBlock { Text = field.Name, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Theme("TextFillColorSecondaryBrush") });
            var shown = new TextBlock
            {
                Text = DisplayValue(field),
                TextWrapping = TextWrapping.Wrap,
                Foreground = field.HasValue && !field.Complex ? Theme("TextFillColorPrimaryBrush") : Theme("TextFillColorTertiaryBrush"),
            };
            Grid.SetColumn(shown, 1);
            row.Children.Add(shown);
            var editable = !field.Complex && field.Type is not (PropertyType.Relation or PropertyType.Unsupported);
            ToolTipService.SetToolTip(row, editable ? "Edit " + field.Name : field.Type == PropertyType.Relation ? "Relations are edited with the paired editor on Mac or iPhone for now." : "Edit this value in a text editor.");
            if (editable)
            {
                row.PointerEntered += (_, _) => row.Background = Theme("SubtleFillColorSecondaryBrush");
                row.PointerExited += (_, _) => row.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                row.Tapped += async (_, _) => await EditPropertyAsync(field);
            }
            InspectorContent.Children.Add(row);
        }
        var add = LinkButton("+ Add property", new Thickness(0, 4, 0, 0));
        add.Click += async (_, _) => await EditPropertyAsync(null);
        InspectorContent.Children.Add(add);

        Section("Outline");
        var headings = Editor.Headings();
        if (headings.Count == 0)
        {
            InspectorContent.Children.Add(Muted("No headings"));
        }
        foreach (var (index, level, text) in headings)
        {
            var button = LinkButton(text, new Thickness(8 + (level - 1) * 12, 0, 0, 0));
            button.Click += (_, _) => Editor.RevealBlock(index);
            InspectorContent.Children.Add(button);
        }

        Section("Backlinks");
        var sources = _backlinks.Find(library.All, session.RelativePath);
        if (sources.Count == 0)
        {
            InspectorContent.Children.Add(Muted("No notes link here yet"));
        }
        foreach (var source in sources.OrderBy(note => note.Title, StringComparer.CurrentCultureIgnoreCase))
        {
            var button = LinkButton(source.Title, new Thickness(0));
            ToolTipService.SetToolTip(button, source.Path);
            var path = source.Path;
            button.Click += (_, _) => ActivateNotePath(path);
            InspectorContent.Children.Add(button);
        }
    }

    private static string DisplayValue(PropertyField field)
    {
        if (field.Complex) return "Complex value (edit in a text editor)";
        if (!field.HasValue) return "—";
        return field.Type switch
        {
            PropertyType.Checkbox => field.Checked ? "Yes" : "No",
            PropertyType.Date when field.Display is { } day => PropertyEditing.FormatDay(day, AppSettings.Current.DateFormat),
            _ => field.Display is { Length: > 0 } text ? text : "—",
        };
    }

    private (string Name, PropertyInput Input)? _pendingProperty;

    /// <summary>The macOS "Edit property" sheet: name (new properties only),
    /// type for undefined properties, a value control per type, Clear value.</summary>
    private async Task EditPropertyAsync(PropertyField? field)
    {
        if (_session is not { } session || _library is not { } library) return;
        var definition = field?.Definition;
        var panel = new StackPanel { Spacing = 10, MinWidth = 380 };
        var name = new TextBox { Header = "Name", Text = field?.Name ?? string.Empty, IsEnabled = field is null };
        panel.Children.Add(name);
        var types = new[] { PropertyType.Text, PropertyType.Url, PropertyType.Number, PropertyType.Date, PropertyType.Checkbox, PropertyType.List };
        var type = new ComboBox { Header = "Type", MinWidth = 200 };
        foreach (var option in types)
        {
            type.Items.Add(new ComboBoxItem { Content = option == PropertyType.Url ? "URL" : option.ToString(), Tag = option });
        }
        type.SelectedIndex = Math.Max(0, Array.IndexOf(types, field?.Type ?? PropertyType.Text));
        if (definition is null) panel.Children.Add(type);
        var valueHost = new StackPanel { Spacing = 6 };
        panel.Children.Add(valueHost);
        var issue = new TextBlock { Foreground = new SolidColorBrush(Microsoft.UI.Colors.IndianRed), TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(issue);

        TextBox? text = null;
        CheckBox? check = null;
        CalendarDatePicker? date = null;
        List<CheckBox>? choices = null;
        PropertyType Current() => definition?.Type ?? ((type.SelectedItem as ComboBoxItem)?.Tag is PropertyType selected ? selected : PropertyType.Text);
        void BuildValue()
        {
            valueHost.Children.Clear();
            text = null;
            check = null;
            date = null;
            choices = null;
            var kind = Current();
            if (kind == PropertyType.Checkbox)
            {
                check = new CheckBox { Content = "Checked", IsChecked = field?.Checked == true };
                valueHost.Children.Add(check);
            }
            else if (kind == PropertyType.List && definition is { Options.Count: > 0 } listDefinition)
            {
                var boxes = new List<CheckBox>();
                foreach (var option in listDefinition.Options)
                {
                    var box = new CheckBox { Content = option, IsChecked = field?.Items.Any(item => item.Equals(option, StringComparison.OrdinalIgnoreCase)) == true };
                    box.Checked += (_, _) =>
                    {
                        if (!listDefinition.Multiple)
                        {
                            foreach (var other in boxes.Where(other => other != box)) other.IsChecked = false;
                        }
                    };
                    boxes.Add(box);
                    valueHost.Children.Add(box);
                }
                choices = boxes;
            }
            else if (kind == PropertyType.Date)
            {
                date = new CalendarDatePicker { Header = "Date", PlaceholderText = AppSettings.Current.DateFormat };
                if (field?.Display is { } day && PropertyEditing.ParseDay(day, AppSettings.Current.DateFormat) is { } iso)
                {
                    date.Date = new DateTimeOffset(DateTime.ParseExact(iso, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
                }
                valueHost.Children.Add(date);
            }
            else
            {
                text = new TextBox
                {
                    Header = kind == PropertyType.List ? "Values, separated by commas" : "Value",
                    Text = field?.HasValue == true ? field.Display ?? string.Empty : string.Empty,
                };
                valueHost.Children.Add(text);
            }
        }
        type.SelectionChanged += (_, _) => BuildValue();
        BuildValue();

        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = field is null ? "Add property" : "Edit property",
            Content = panel,
            PrimaryButtonText = "Save",
            SecondaryButtonText = field?.HasValue == true ? "Clear value" : string.Empty,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = (Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default,
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            try
            {
                var kind = Current();
                PropertyInput input = kind switch
                {
                    PropertyType.Checkbox => new PropertyInput(kind, Checked: check?.IsChecked == true),
                    PropertyType.Date => new PropertyInput(kind, date?.Date is { } picked
                        ? picked.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
                        : throw new NoteOperationException("Choose a valid calendar date.")),
                    PropertyType.List when choices is not null => new PropertyInput(kind, Items: choices.Where(box => box.IsChecked == true).Select(box => (string)box.Content).Order(StringComparer.Ordinal).ToList()),
                    _ => new PropertyInput(kind, text?.Text ?? string.Empty),
                };
                _pendingProperty = (name.Text.Trim(), input);
            }
            catch (NoteOperationException error)
            {
                issue.Text = error.Message;
                args.Cancel = true;
            }
        };
        _pendingProperty = null;
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Secondary && field is not null)
        {
            await WritePropertyAsync(session, library, field.Name, null, definition);
        }
        else if (result == ContentDialogResult.Primary && _pendingProperty is { } pending)
        {
            await WritePropertyAsync(session, library, pending.Name, pending.Input, definition);
        }
    }

    /// <summary>MacWorkspace.setProperty: save, write the front matter change
    /// against the saved revision, then reload the note.</summary>
    private async Task WritePropertyAsync(global::Zerus.App.Editor.NoteSession session, VaultLibrary library, string name, PropertyInput? input, PropertyDefinition? definition)
    {
        await session.SaveAsync();
        if (session.State is global::Zerus.App.Editor.SaveState.Conflict or global::Zerus.App.Editor.SaveState.Failed)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't update the property", "Save or reload your changes first. " + session.LastError);
            return;
        }
        try
        {
            var path = session.AbsolutePath;
            var revision = session.Revision;
            await Task.Run(() =>
            {
                var content = VaultFiles.ReadText(path);
                var updated = PropertyEditing.Set(content, name, input, definition);
                if (updated != content) NoteEdit.AtomicWrite(path, updated, revision);
            });
            await session.ReloadAsync();
            if (ReferenceEquals(session, _session))
            {
                Editor.Reload();
                UpdateSaveStatus();
            }
            NoteSaved(await Task.Run(() => Vault.ReadNote(library.Root, session.RelativePath)));
            RefreshInspector();
        }
        catch (Exception error) when (error is NoteOperationException or EditException or IOException or UnauthorizedAccessException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't update the property", error is EditException { Kind: EditErrorKind.Conflict }
                ? "The note changed outside Zerus. It will reload; try again."
                : error.Message);
        }
    }

    private void Section(string title) => InspectorContent.Children.Add(new TextBlock
    {
        Text = title,
        Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
        Margin = new Thickness(0, InspectorContent.Children.Count == 0 ? 0 : 16, 0, 4),
    });

    private static TextBlock Muted(string text) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        Foreground = Theme("TextFillColorTertiaryBrush"),
    };

    private static HyperlinkButton LinkButton(string text, Thickness margin) => new()
    {
        Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis },
        Padding = new Thickness(4, 3, 4, 3),
        Margin = margin,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Left,
    };

    /// <summary>Theme brushes for the window's chosen theme (application
    /// resources follow the Windows theme instead).</summary>
    private static Brush Theme(string key) => global::Zerus.App.Editor.BlockRow.Brush(key);
}
