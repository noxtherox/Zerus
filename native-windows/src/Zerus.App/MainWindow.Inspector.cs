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
        var properties = NoteOperations.VisibleProperties(content);
        if (properties.Count == 0)
        {
            InspectorContent.Children.Add(Muted("No properties"));
        }
        foreach (var (key, value, _) in properties)
        {
            var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new TextBlock { Text = key, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Theme("TextFillColorSecondaryBrush") });
            var shown = new TextBlock
            {
                Text = value ?? "Complex value (edit in a text editor)",
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                Foreground = value is null ? Theme("TextFillColorTertiaryBrush") : Theme("TextFillColorPrimaryBrush"),
            };
            Grid.SetColumn(shown, 1);
            row.Children.Add(shown);
            InspectorContent.Children.Add(row);
        }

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
