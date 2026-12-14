using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Zerus.App.Models;
using Zerus.App.Properties;
using Zerus.Core;
using Zerus.Core.Properties;

namespace Zerus.App;

/// <summary>
/// The inspector (macOS ⌥⌘I, MacWorkspaceView <c>inspectorView</c>):
/// Properties, Revisions, Relations (with Backlinks), Outline and
/// Attachments in the order and collapsed state shared by every device in
/// <c>.zerus/properties-pane.json</c> (MacPropertiesPane), then the note's path.
/// </summary>
public sealed partial class MainWindow
{
    private readonly Backlinks _backlinks = new();
    private string? _paneIssue;
    private bool _paneSaving;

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
        RegisterPropertiesPeer();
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
            // Per vault on this PC (MacNavigationState.inspector); the global
            // value is the default for vaults that never chose.
            SaveVaultInspector(open);
            AppSettings.Current.InspectorOpen = open;
            AppSettings.Current.Save();
        }
        RefreshInspector();
    }

    /// <summary>Rebuilds the inspector for the open note (cheap; called after
    /// opening, saving and outside changes). The pane layout is read again
    /// each time, so changes from other devices and windows show up.</summary>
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
        var layout = PaneLayout.Default;
        var ready = true;
        try
        {
            layout = PropertiesPane.Read(library.Root);
            if (!_paneSaving) _paneIssue = null;
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _paneIssue = error.Message;
            ready = false;
        }
        if (_paneIssue is { } issue)
        {
            var problem = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 10) };
            problem.Children.Add(new TextBlock { Text = issue, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Microsoft.UI.Colors.IndianRed) });
            var refresh = new Button { Content = "Refresh pane layout" };
            refresh.Click += (_, _) => { _paneIssue = null; RefreshInspector(); };
            problem.Children.Add(refresh);
            InspectorContent.Children.Add(problem);
        }
        foreach (var section in layout.Order)
        {
            if (section != layout.Order[0])
            {
                InspectorContent.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 8, 0, 8), Background = Theme("DividerStrokeColorDefaultBrush") });
            }
            var collapsed = layout.Collapsed.Contains(section);
            InspectorContent.Children.Add(SectionHeader(library.Root, layout, section, collapsed, ready));
            if (collapsed) continue;
            switch (section)
            {
                case PaneSection.Properties: PropertiesContent(library, session, content); break;
                case PaneSection.Revisions: RevisionsContent(library, session, content); break;
                case PaneSection.Relations: RelationsContent(library, session, content); break;
                case PaneSection.Outline: OutlineContent(); break;
                case PaneSection.Attachments: AttachmentsContent(library, session, content); break;
            }
        }
        InspectorContent.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 8, 0, 8), Background = Theme("DividerStrokeColorDefaultBrush") });
        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        footer.Children.Add(new FontIcon { Glyph = "", FontSize = 11, Foreground = Theme("TextFillColorTertiaryBrush") });
        footer.Children.Add(new TextBlock { Text = session.RelativePath, FontSize = 11, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Foreground = Theme("TextFillColorTertiaryBrush") });
        InspectorContent.Children.Add(footer);
    }

    /// <summary>MacPaneHeader: click to collapse or expand; the ⋯ menu or a drag
    /// onto another heading moves the section.</summary>
    private Grid SectionHeader(string root, PaneLayout layout, PaneSection section, bool collapsed, bool ready)
    {
        var title = PaneLayout.Title(section);
        var header = new Grid { Height = 26 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var quickRevision = section == PaneSection.Revisions && _session is { } current && !NoteOperations.IsTrashed(current.RelativePath) ? current : null;
        if (quickRevision is not null) header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        label.Children.Add(new FontIcon { Glyph = collapsed ? "" : "", FontSize = 9 });
        label.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), FontSize = 10.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, CharacterSpacing = 80 });
        var toggle = new Button
        {
            Content = label,
            Padding = new Thickness(4, 2, 4, 2),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Foreground = Theme("TextFillColorSecondaryBrush"),
            IsEnabled = ready && !_paneSaving,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, (collapsed ? "Expand " : "Collapse ") + title);
        toggle.Click += async (_, _) => await ChangePaneAsync(root, new PaneChange.Collapse(section, !collapsed));
        header.Children.Add(toggle);
        var optionsColumn = 1;
        if (quickRevision is not null)
        {
            var addRevision = new Button
            {
                Content = new FontIcon { Glyph = "", FontSize = 11 },
                Padding = new Thickness(5, 2, 5, 2),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Opacity = 0.7,
                IsEnabled = !WindowBusy,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(addRevision, "New revision");
            ToolTipService.SetToolTip(addRevision, "New revision");
            addRevision.Click += async (_, _) => await QuickCreateRevisionAsync(quickRevision);
            Grid.SetColumn(addRevision, 1);
            header.Children.Add(addRevision);
            optionsColumn = 2;
        }
        var menu = new MenuFlyout();
        var up = new MenuFlyoutItem { Text = "Move Up", IsEnabled = layout.Order[0] != section };
        up.Click += async (_, _) => await ChangePaneAsync(root, new PaneChange.MoveBy(section, -1));
        var down = new MenuFlyoutItem { Text = "Move Down", IsEnabled = layout.Order[^1] != section };
        down.Click += async (_, _) => await ChangePaneAsync(root, new PaneChange.MoveBy(section, 1));
        menu.Items.Add(up);
        menu.Items.Add(down);
        var options = new Button
        {
            Content = new FontIcon { Glyph = "", FontSize = 11 },
            Padding = new Thickness(6, 2, 6, 2),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Opacity = 0.55,
            Flyout = menu,
            IsEnabled = ready && !_paneSaving,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(options, title + " section options");
        ToolTipService.SetToolTip(options, "Move " + title);
        Grid.SetColumn(options, optionsColumn);
        header.Children.Add(options);
        PaneDrag(root, header, toggle, section, ready);
        return header;
    }

    private const string PaneDragPrefix = "zerus-pane-section:";

    /// <summary>MacPaneHeader.onDrag / MacPaneDrop: a heading drags onto another
    /// heading, which puts the dragged section in that section's place.</summary>
    private void PaneDrag(string root, Grid header, Button title, PaneSection section, bool ready)
    {
        header.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        header.AllowDrop = true;
        // The title button covers most of the heading, so it is the drag source too.
        foreach (var source in new UIElement[] { header, title })
        {
            source.CanDrag = ready && !_paneSaving;
            source.DragStarting += (_, args) =>
            {
                args.Data.SetText(PaneDragPrefix + PaneLayout.Id(section));
                args.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
            };
        }
        header.DragOver += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                if (!_paneSaving && await DraggedPaneSection(args.DataView) is { } dragged && dragged != section)
                {
                    args.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
                    args.DragUIOverride.Caption = "Move to " + PaneLayout.Title(section);
                }
            }
            finally
            {
                deferral.Complete();
            }
        };
        header.Drop += async (_, args) =>
        {
            if (!ready || _paneSaving || await DraggedPaneSection(args.DataView) is not { } dragged || dragged == section) return;
            await ChangePaneAsync(root, new PaneChange.Move(dragged, section));
        };
    }

    private static async Task<PaneSection?> DraggedPaneSection(Windows.ApplicationModel.DataTransfer.DataPackageView data)
    {
        if (!data.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text)) return null;
        var text = await data.GetTextAsync();
        if (!text.StartsWith(PaneDragPrefix, StringComparison.Ordinal)) return null;
        var id = text[PaneDragPrefix.Length..];
        foreach (var candidate in Enum.GetValues<PaneSection>())
        {
            if (PaneLayout.Id(candidate) == id) return candidate;
        }
        return null;
    }

    /// <summary>MacWorkspace.changePane: writes the shared layout, then every
    /// window on the vault redraws its inspector.</summary>
    private async Task ChangePaneAsync(string root, PaneChange change)
    {
        if (_paneSaving) return;
        _paneSaving = true;
        _paneIssue = null;
        try
        {
            await Task.Run(() => PropertiesPane.Change(root, change));
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _paneIssue = error.Message;
        }
        finally
        {
            _paneSaving = false;
        }
        PropertiesUi.LayoutChanged(root);
        RefreshInspector();
    }

    private void PropertiesContent(VaultLibrary library, global::Zerus.App.Editor.NoteSession session, string content)
    {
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
        // Relation properties live in the Relations section.
        var fields = PropertyEditing.Fields(definitions, content).Where(field => field.Definition?.Type != PropertyType.Relation).ToList();
        if (fields.Count == 0)
        {
            InspectorContent.Children.Add(Muted("No properties"));
        }
        foreach (var field in fields)
        {
            InspectorContent.Children.Add(PropertyRow(session, library, field));
        }
        var add = LinkButton("+ Add property", new Thickness(0, 4, 0, 0));
        add.Click += async (_, _) => await EditPropertyAsync(null);
        InspectorContent.Children.Add(add);
    }

    /// <summary>MacInspectorPropertyRow: type glyph, name and a type-aware
    /// value. The row edits on click; checkboxes toggle in place, URLs open
    /// on click with a trailing edit button, lists show chips, and the
    /// context menu offers "Edit property…".</summary>
    private FrameworkElement PropertyRow(global::Zerus.App.Editor.NoteSession session, VaultLibrary library, PropertyField field)
    {
        var kind = PropertyRows.Kind(field);
        var editable = PropertyRows.Editable(field);
        var grid = new Grid { ColumnSpacing = 8, MinHeight = 22 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(116) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var key = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        key.Children.Add(new FontIcon { Glyph = PropertyRows.Glyph(field.Type), FontSize = 11, Width = 16, Foreground = Theme("TextFillColorTertiaryBrush") });
        key.Children.Add(new TextBlock { Text = field.Name, MaxWidth = 94, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Theme("TextFillColorSecondaryBrush") });
        ToolTipService.SetToolTip(key, field.Name);
        grid.Children.Add(key);
        var value = PropertyValueView(session, library, field, kind, editable);
        Grid.SetColumn(value, 1);
        grid.Children.Add(value);

        var menu = new MenuFlyout();
        var edit = new MenuFlyoutItem { Text = "Edit property…", Icon = new FontIcon { Glyph = "" }, IsEnabled = editable };
        edit.Click += async (_, _) => await EditPropertyAsync(field);
        menu.Items.Add(edit);

        FrameworkElement row;
        if (editable && kind is not (PropertyRowKind.Checkbox or PropertyRowKind.Link))
        {
            // The whole row is a button (Invoke edits), like the Mac's tap target.
            var button = new Button
            {
                Content = grid,
                Padding = new Thickness(6, 3, 6, 3),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                CornerRadius = new CornerRadius(6),
            };
            button.Click += async (_, _) => await EditPropertyAsync(field);
            ToolTipService.SetToolTip(button, "Edit " + field.Name);
            row = button;
        }
        else
        {
            var border = new Border { Child = grid, Padding = new Thickness(6, 3, 6, 3), CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            border.PointerEntered += (_, _) => border.Background = Theme("SubtleFillColorSecondaryBrush");
            border.PointerExited += (_, _) => border.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            if (!editable) ToolTipService.SetToolTip(border, "This value uses YAML the inspector does not edit. It is kept unchanged.");
            row = border;
        }
        row.ContextFlyout = menu;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, field.Name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(row, kind switch
        {
            PropertyRowKind.Preserved => "Preserved YAML",
            PropertyRowKind.Empty => "Empty",
            _ => DisplayValue(field),
        });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(row, "PropertyRow:" + field.Name);
        if (App.Automation && Environment.GetEnvironmentVariable("ZERUS_TEST_PROPERTY_MENU") is { Length: > 0 } target
            && target.Equals(field.Name, StringComparison.OrdinalIgnoreCase) && editable && !_propertyMenuTested)
        {
            // Opens the row's own context menu (UIA cannot right-click); its
            // "Edit property…" item is then invoked through UI Automation.
            // Startup focus changes can light-dismiss it and a refresh replaces
            // the row, so it reopens (a few times) until the item is chosen.
            edit.Click += (_, _) => _propertyMenuTested = true;
            var opens = 0;
            async void Show()
            {
                await Task.Delay(1000);
                if (_propertyMenuTested || opens >= 8 || row.XamlRoot is null || row.Parent is null) return;
                opens++;
                menu.ShowAt(row, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { ShowMode = Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowMode.Standard });
            }
            row.Loaded += (_, _) => Show();
            menu.Closed += (_, _) => Show();
        }
        return row;
    }

    private bool _propertyMenuTested;

    private FrameworkElement PropertyValueView(global::Zerus.App.Editor.NoteSession session, VaultLibrary library, PropertyField field, PropertyRowKind kind, bool editable)
    {
        switch (kind)
        {
            case PropertyRowKind.Preserved:
                return new TextBlock { Text = "Preserved YAML", FontStyle = Windows.UI.Text.FontStyle.Italic, Foreground = Theme("TextFillColorTertiaryBrush") };
            case PropertyRowKind.Checkbox:
                var box = new CheckBox { IsChecked = field.Checked, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), IsEnabled = editable };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, field.Name);
                ToolTipService.SetToolTip(box, field.Name);
                async void Toggled(object sender, RoutedEventArgs args)
                {
                    box.IsEnabled = false;
                    await WritePropertyAsync(session, library, field.Name, PropertyRows.Toggle(box.IsChecked == true), field.Definition);
                    // Redraw either way, so a failed write shows the stored value again.
                    RefreshInspector();
                }
                box.Checked += Toggled;
                box.Unchecked += Toggled;
                return box;
            case PropertyRowKind.Empty:
                return new TextBlock { Text = "Empty", Foreground = Theme("TextFillColorDisabledBrush") };
            case PropertyRowKind.Chips:
                var chips = new global::Zerus.App.Collections.WrapPanel { Spacing = 4 };
                foreach (var item in PropertyRows.Chips(field))
                {
                    chips.Children.Add(new Border
                    {
                        Child = new TextBlock { Text = item, FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.Medium, MaxWidth = 150, TextTrimming = TextTrimming.CharacterEllipsis },
                        Padding = new Thickness(7, 2, 7, 2),
                        CornerRadius = new CornerRadius(9),
                        Background = global::Zerus.App.Collections.CollectionCards.Tint(0.14),
                    });
                }
                return chips;
            case PropertyRowKind.Link:
                var display = field.Display ?? string.Empty;
                var line = new Grid { ColumnSpacing = 4 };
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var shortText = new TextBlock { Text = PropertyRows.ShortUrl(display), TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Theme("AccentTextFillColorPrimaryBrush") };
                if (PropertyRows.OpenableUrl(display) is { } uri)
                {
                    var open = new HyperlinkButton { Content = shortText, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Left };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(open, "Open link");
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(open, display);
                    ToolTipService.SetToolTip(open, "Open " + display);
                    open.Click += async (_, _) => await OpenPropertyUrlAsync(uri);
                    line.Children.Add(open);
                }
                else
                {
                    ToolTipService.SetToolTip(shortText, display);
                    line.Children.Add(shortText);
                }
                if (editable)
                {
                    var pencil = new Button
                    {
                        Content = new FontIcon { Glyph = "", FontSize = 11 },
                        Padding = new Thickness(4, 2, 4, 2),
                        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                        BorderThickness = new Thickness(0),
                        Opacity = 0.55,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pencil, "Edit link");
                    ToolTipService.SetToolTip(pencil, "Edit " + field.Name);
                    pencil.Click += async (_, _) => await EditPropertyAsync(field);
                    Grid.SetColumn(pencil, 1);
                    line.Children.Add(pencil);
                }
                return line;
            default:
                return new TextBlock
                {
                    Text = DisplayValue(field),
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 3,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = Theme("TextFillColorPrimaryBrush"),
                };
        }
    }

    /// <summary>Opens a URL property in the default browser (http, https and
    /// mailto only). Under automation nothing is launched: the address is
    /// appended to <c>ZERUS_TEST_OPENED_URLS</c> instead.</summary>
    private async Task OpenPropertyUrlAsync(Uri uri)
    {
        if (App.Automation)
        {
            if (Environment.GetEnvironmentVariable("ZERUS_TEST_OPENED_URLS") is { Length: > 0 } log)
            {
                await File.AppendAllTextAsync(log, uri.AbsoluteUri + Environment.NewLine);
            }
            return;
        }
        if (!await Windows.System.Launcher.LaunchUriAsync(uri))
        {
            ShowStatus(InfoBarSeverity.Warning, "Couldn't open the link", uri.AbsoluteUri);
        }
    }

    /// <summary>MacInspectorRevisionCard: the current revision and Version History.</summary>
    private void RevisionsContent(VaultLibrary library, global::Zerus.App.Editor.NoteSession session, string content)
    {
        InspectorRevisions revisions;
        try
        {
            revisions = InspectorData.Revisions(library.Root, session.RelativePath, content);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            revisions = new InspectorRevisions(null, null, 0, error.Message);
        }
        if (revisions.Issue is not null)
        {
            InspectorContent.Children.Add(Muted("Revisions unavailable — browse for details"));
        }
        var card = new Grid { ColumnSpacing = 8 };
        card.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        card.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        card.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        card.Children.Add(new FontIcon { Glyph = "", FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Foreground = Theme("TextFillColorSecondaryBrush") });
        var text = new StackPanel { Spacing = 1 };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        line.Children.Add(new TextBlock { Text = revisions.CurrentNumber is { } number ? $"Revision {number}" : "No revisions yet", FontWeight = Microsoft.UI.Text.FontWeights.Medium });
        if (revisions.CurrentNumber is not null)
        {
            line.Children.Add(new Border
            {
                Padding = new Thickness(5, 0, 5, 1),
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x2E, 0x2E, 0xA0, 0x43)),
                Child = new TextBlock { Text = "Current", FontSize = 10.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = new SolidColorBrush(Microsoft.UI.Colors.SeaGreen) },
            });
        }
        text.Children.Add(line);
        if (revisions.Date is { } date) text.Children.Add(new TextBlock { Text = DateDisplay.DayTime(date), FontSize = 11, Foreground = Theme("TextFillColorTertiaryBrush") });
        Grid.SetColumn(text, 1);
        card.Children.Add(text);
        if (revisions.Count > 1)
        {
            var count = new TextBlock { Text = revisions.Count.ToString(System.Globalization.CultureInfo.CurrentCulture), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Foreground = Theme("TextFillColorTertiaryBrush") };
            Grid.SetColumn(count, 2);
            card.Children.Add(count);
        }
        var browse = new Button
        {
            Content = card,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(9, 7, 9, 7),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(browse, "Browse revisions");
        // Browse opens on the current revision; the link on Automatic history (MacInspectorRevisionCard).
        browse.Click += (_, _) => ShowHistory(session, automatic: false);
        InspectorContent.Children.Add(browse);
        var history = LinkButton("Automatic history", new Thickness(0, 4, 0, 0));
        history.Click += (_, _) => ShowHistory(session, automatic: true);
        InspectorContent.Children.Add(history);
        string? historyIssue;
        try
        {
            historyIssue = InspectorData.HistoryIssue(library.Root, session.RelativePath);
        }
        catch (Exception error) when (error is System.Text.Json.JsonException or ArgumentException)
        {
            historyIssue = error.Message;
        }
        if (historyIssue is not null)
        {
            var unavailable = Muted("History unavailable — browse for details");
            ToolTipService.SetToolTip(unavailable, historyIssue);
            InspectorContent.Children.Add(unavailable);
        }
    }

    /// <summary>Relations (MacWorkspaceView <c>relationsContent</c>): each
    /// visible relation with its linked notes, then Backlinks.</summary>
    private void RelationsContent(VaultLibrary library, global::Zerus.App.Editor.NoteSession session, string content)
    {
        if (_relationUndo is { } undo && undo.Root == library.Root && undo.SourcePath == session.RelativePath)
        {
            var banner = new Grid { ColumnSpacing = 6, Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(7), Background = Theme("SubtleFillColorSecondaryBrush"), Margin = new Thickness(0, 0, 0, 4) };
            banner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            banner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            banner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            banner.Children.Add(new TextBlock { Text = $"Removed “{undo.Title}” from {undo.Relation}", TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Theme("TextFillColorSecondaryBrush") });
            var again = new HyperlinkButton { Content = "Undo", Padding = new Thickness(4, 0, 4, 0) };
            ToolTipService.SetToolTip(again, "Link this note again on both sides");
            again.Click += async (_, _) => await UndoRelationRemovalAsync();
            Grid.SetColumn(again, 1);
            banner.Children.Add(again);
            var dismiss = new Button { Content = new FontIcon { Glyph = "", FontSize = 9 }, Padding = new Thickness(4), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dismiss, "Dismiss");
            dismiss.Click += (_, _) => { _relationUndo = null; RefreshInspector(); };
            Grid.SetColumn(dismiss, 2);
            banner.Children.Add(dismiss);
            InspectorContent.Children.Add(banner);
        }
        List<(FolderProperty Definition, List<RelationTarget> Targets)> relations;
        try
        {
            relations = InspectorData.Relations(library.Root, session.RelativePath, content, library.All);
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            relations = [];
            InspectorContent.Children.Add(Muted(error.Message));
        }
        foreach (var (definition, targets) in relations)
        {
            var name = definition.Name;
            InspectorContent.Children.Add(GroupHeader(name, targets.Count, "", () => _ = EditRelationAsync(name)));
            if (targets.Count == 0)
            {
                InspectorContent.Children.Add(Muted("None linked"));
            }
            foreach (var target in targets)
            {
                InspectorContent.Children.Add(NoteLink(target.Title, target.Folder is { } folder ? (folder.Length == 0 ? "Vault root" : folder) : "Unavailable", target.Path,
                    remove: () => _ = RemoveRelationTargetAsync(name, target), removeHelp: "Remove from " + name));
            }
        }
        if (!NoteOperations.IsTrashed(session.RelativePath) && !session.RelativePath.StartsWith(".zerus/", StringComparison.Ordinal))
        {
            var owner = session.RelativePath.Contains('/', StringComparison.Ordinal)
                ? session.RelativePath[..session.RelativePath.LastIndexOf('/')]
                : string.Empty;
            var ownerLabel = owner.Length == 0 ? "Vault root" : owner;
            var addContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            addContent.Children.Add(new FontIcon { Glyph = "", FontSize = 11 });
            addContent.Children.Add(new TextBlock { Text = "Add relation", FontSize = 12 });
            var addRelation = new Button
            {
                Content = addContent,
                HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 4, 10, 4),
                Margin = new Thickness(2, 6, 0, 4),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Foreground = Theme("AccentTextFillColorPrimaryBrush"),
                IsEnabled = !WindowBusy,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(addRelation, "Add relation");
            ToolTipService.SetToolTip(addRelation, "Define a relation for " + ownerLabel);
            var notePath = session.RelativePath;
            addRelation.Click += async (_, _) => await AddInspectorRelationAsync(notePath);
            InspectorContent.Children.Add(addRelation);
        }
        var sources = _backlinks.Find(library.All, session.RelativePath);
        InspectorContent.Children.Add(GroupHeader("Backlinks", sources.Count, "", null));
        if (sources.Count == 0)
        {
            InspectorContent.Children.Add(Muted("No notes link here yet"));
        }
        foreach (var source in sources.OrderBy(note => note.Title, StringComparer.CurrentCultureIgnoreCase))
        {
            InspectorContent.Children.Add(NoteLink(source.Title, source.Folder.Length == 0 ? "Vault root" : source.Folder, source.Path, null, null));
        }
    }

    /// <summary>MacInspectorGroupHeader: icon, name, count and an optional edit (+) button.</summary>
    private static Grid GroupHeader(string title, int count, string glyph, Action? edit)
    {
        var header = new Grid { ColumnSpacing = 5, Margin = new Thickness(4, 6, 0, 2) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new FontIcon { Glyph = glyph, FontSize = 11, Foreground = Theme("TextFillColorSecondaryBrush") });
        var text = new TextBlock { Text = count > 0 ? $"{title}  {count}" : title, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Theme("TextFillColorSecondaryBrush"), TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(text, 1);
        header.Children.Add(text);
        if (edit is not null)
        {
            var button = new Button { Content = new FontIcon { Glyph = "", FontSize = 11 }, Padding = new Thickness(4), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Edit " + title);
            ToolTipService.SetToolTip(button, "Edit " + title);
            button.Click += (_, _) => edit();
            Grid.SetColumn(button, 2);
            header.Children.Add(button);
        }
        return header;
    }

    /// <summary>MacInspectorNoteLink: a linked note (title and folder) that
    /// opens it, with a remove button for relation values.</summary>
    private Grid NoteLink(string title, string detail, string? path, Action? remove, string? removeHelp)
    {
        var row = new Grid { ColumnSpacing = 4, Margin = new Thickness(0, 1, 0, 1) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Spacing = 1 };
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        top.Children.Add(new FontIcon { Glyph = path is null ? "" : "", FontSize = 11, Foreground = path is null ? new SolidColorBrush(Microsoft.UI.Colors.Orange) : Theme("AccentTextFillColorPrimaryBrush") });
        top.Children.Add(new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(top);
        text.Children.Add(new TextBlock { Text = detail, FontSize = 11, Foreground = Theme("TextFillColorTertiaryBrush"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(17, 0, 0, 0) });
        var open = new Button
        {
            Content = text,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(8, 5, 8, 5),
            IsEnabled = path is not null,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(open, title);
        ToolTipService.SetToolTip(open, path ?? "This link could not be found in the vault.");
        if (path is not null) open.Click += (_, _) => ActivateNotePath(path);
        row.Children.Add(open);
        if (remove is not null)
        {
            var button = new Button { Content = new FontIcon { Glyph = "", FontSize = 11 }, Padding = new Thickness(6), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, removeHelp ?? "Remove relation");
            ToolTipService.SetToolTip(button, removeHelp);
            button.Click += (_, _) => remove();
            Grid.SetColumn(button, 1);
            row.Children.Add(button);
        }
        return row;
    }

    private readonly List<HyperlinkButton> _outlineButtons = [];
    private bool _outlineFollowsEditor;

    private void OutlineContent()
    {
        if (!_outlineFollowsEditor)
        {
            _outlineFollowsEditor = true;
            Editor.VisibleHeadingChanged += (_, _) => MarkVisibleHeading();
        }
        _outlineButtons.Clear();
        var headings = Editor.Headings();
        if (headings.Count == 0)
        {
            InspectorContent.Children.Add(Muted("No headings in this note."));
        }
        // MacOutlineView: depth relative to the shallowest heading, with air
        // where the outline climbs back out of a section.
        var level0 = headings.Count == 0 ? 1 : headings.Min(heading => heading.Level);
        var previous = 0;
        foreach (var (index, level, text) in headings)
        {
            var depth = level - level0;
            var gap = _outlineButtons.Count > 0 && depth < previous;
            previous = depth;
            var button = LinkButton(text, new Thickness(8 + depth * 12, gap ? 6 : 0, 0, 0));
            button.Click += (_, _) => Editor.RevealBlock(index);
            InspectorContent.Children.Add(button);
            _outlineButtons.Add(button);
        }
        MarkVisibleHeading();
    }

    /// <summary>MacOutlineRow current: the heading at the top of the editor is
    /// tinted with the accent and a leading bar.</summary>
    private void MarkVisibleHeading()
    {
        var current = Editor.VisibleHeading;
        for (var i = 0; i < _outlineButtons.Count; i++)
        {
            var button = _outlineButtons[i];
            var on = i == current;
            button.Background = on ? Theme("SubtleFillColorSecondaryBrush") : null;
            button.BorderBrush = on ? Theme("AccentFillColorDefaultBrush") : null;
            button.BorderThickness = on ? new Thickness(2, 0, 0, 0) : new Thickness(0);
            if (button.Content is TextBlock label) label.FontWeight = on ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(button, on ? "Current" : string.Empty);
        }
    }

    /// <summary>Attachments (MacInspectorFileRow): local files the note links
    /// to and file-note backups; Add file and Images.</summary>
    private void AttachmentsContent(VaultLibrary library, global::Zerus.App.Editor.NoteSession session, string content)
    {
        var attachments = InspectorData.Attachments(content);
        if (attachments.Count == 0)
        {
            InspectorContent.Children.Add(Muted("No attachments"));
        }
        foreach (var attachment in attachments)
        {
            var extension = Path.GetExtension(attachment.Name).ToLowerInvariant();
            var glyph = extension switch
            {
                ".png" or ".jpg" or ".jpeg" or ".gif" or ".heic" or ".webp" or ".svg" => "",
                ".pdf" => "",
                ".mov" or ".mp4" or ".m4v" => "",
                ".mp3" or ".m4a" or ".wav" => "",
                ".zip" => "",
                _ => "",
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 11, Foreground = Theme("TextFillColorSecondaryBrush") });
            row.Children.Add(new TextBlock { Text = attachment.Name + (attachment.Backup ? " (backup)" : string.Empty), TextTrimming = TextTrimming.CharacterEllipsis });
            var button = new Button
            {
                Content = row,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(6, 3, 6, 3),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, attachment.Name);
            ToolTipService.SetToolTip(button, attachment.Reference);
            var item = attachment;
            var notePath = session.RelativePath;
            button.Click += (_, _) => OpenAttachment(library.Root, notePath, item);
            InspectorContent.Children.Add(button);
        }
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 4, 0, 0) };
        var attach = LinkButton("Add file", new Thickness(0));
        attach.HorizontalAlignment = HorizontalAlignment.Left;
        attach.Click += async (_, _) => await AttachFileAsync(session);
        actions.Children.Add(attach);
        var images = LinkButton("Images", new Thickness(0));
        images.HorizontalAlignment = HorizontalAlignment.Left;
        images.Click += (_, _) => ShowImages(session);
        actions.Children.Add(images);
        InspectorContent.Children.Add(actions);
    }

    private void OpenAttachment(string root, string notePath, InspectorAttachment attachment)
    {
        var full = attachment.Backup
            ? Path.Combine(root, attachment.Reference.Replace('/', Path.DirectorySeparatorChar))
            : VaultFiles.ResourceCandidates(attachment.Reference, notePath, root).FirstOrDefault(File.Exists);
        if (full is null || !File.Exists(full))
        {
            ShowStatus(InfoBarSeverity.Warning, "File unavailable", $"{attachment.Reference} could not be found in the vault.");
            return;
        }
        if (Links.DocumentPreview.CanPreview(full))
        {
            // A body attachment's text file is edited in place (MacFilePreview); a kept backup is only previewed.
            Links.PreviewWindow.Show(full, attachment.Reference, editableText: !attachment.Backup);
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(full) { UseShellExecute = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't open the file", error.Message);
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
    /// type for undefined properties, a value control per type, Clear value.
    /// Edits the open note, or <paramref name="note"/> (a collection cell).</summary>
    private async Task EditPropertyAsync(PropertyField? field, CollectionNote? note = null)
    {
        var session = _session;
        if ((note is null && session is null) || _library is not { } library) return;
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
                date = new CalendarDatePicker { Header = "Date", PlaceholderText = AppSettings.Current.DateFormat, DateFormat = DateDisplay.PickerFormat };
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
        // MacPropertyEditor.save(): an invalid value, or a write that fails,
        // keeps the sheet open with the reason inline.
        var writtenInDialog = false;
        dialog.PrimaryButtonClick += async (sender, args) =>
        {
            issue.Text = string.Empty;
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
                var chosenName = name.Text.Trim();
                // Validates the name and the value against the definition before anything is written.
                _ = PropertyEditing.Set(note?.Content ?? string.Empty, chosenName, input, definition);
                _pendingProperty = (chosenName, input);
                if (note is null)
                {
                    var deferral = args.GetDeferral();
                    try
                    {
                        writtenInDialog = await WritePropertyAsync(session!, library, chosenName, input, definition, message => issue.Text = message);
                        if (!writtenInDialog) args.Cancel = true;
                    }
                    finally
                    {
                        deferral.Complete();
                    }
                }
            }
            catch (NoteOperationException error)
            {
                issue.Text = error.Message;
                args.Cancel = true;
            }
        };
        _pendingProperty = null;
        var result = await dialog.ShowAsync();
        if (note is not null)
        {
            if (result == ContentDialogResult.Secondary && field is not null) await WriteCollectionPropertyAsync(note, field.Name, null, definition);
            else if (result == ContentDialogResult.Primary && _pendingProperty is { } chosen) await WriteCollectionPropertyAsync(note, chosen.Name, chosen.Input, definition);
        }
        else if (result == ContentDialogResult.Secondary && field is not null)
        {
            await WritePropertyAsync(session!, library, field.Name, null, definition);
        }
        else if (result == ContentDialogResult.Primary && !writtenInDialog && _pendingProperty is { } pending)
        {
            await WritePropertyAsync(session!, library, pending.Name, pending.Input, definition);
        }
    }

    /// <summary>MacWorkspace.setProperty: save, write the front matter change
    /// against the saved revision, then reload the note.</summary>
    /// <returns>Whether the property was written; failures go to
    /// <paramref name="report"/> (the editor sheet) or the status bar.</returns>
    private async Task<bool> WritePropertyAsync(global::Zerus.App.Editor.NoteSession session, VaultLibrary library, string name, PropertyInput? input, PropertyDefinition? definition, Action<string>? report = null)
    {
        void Fail(string message)
        {
            if (report is not null) report(message);
            else ShowStatus(InfoBarSeverity.Error, "Couldn't update the property", message);
        }
        await session.SaveAsync();
        if (session.State is global::Zerus.App.Editor.SaveState.Conflict or global::Zerus.App.Editor.SaveState.Failed)
        {
            Fail("Save or reload your changes first. " + session.LastError);
            return false;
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
            return true;
        }
        catch (Exception error) when (error is NoteOperationException or EditException or IOException or UnauthorizedAccessException)
        {
            Fail(error is EditException { Kind: EditErrorKind.Conflict }
                ? "The note changed outside Zerus. It will reload; try again."
                : error.Message);
            return false;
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
