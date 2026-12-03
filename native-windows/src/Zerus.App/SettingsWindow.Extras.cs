using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Zerus.App.Models;

namespace Zerus.App;

/// <summary>
/// Settings sections added for macOS parity: interface zoom and text size
/// (MacInterfaceZoom/MacInterfaceText), custom colours and saved themes
/// (MacThemeSettingsView), spacing presets and advanced typography
/// (MacTypography), the Markdown file association (MacDesktopFileOpen) and
/// the CLI metadata review (MacCLISetupView).
/// </summary>
internal sealed partial class SettingsWindow
{
    private static string _currentPage = "General";

    /// <summary>Rebuilds the current page after a change that affects other
    /// controls on it, keeping the scroll position.</summary>
    private static void Refresh()
    {
        if (_open is not { } window) return;
        var offset = window._scroller.VerticalOffset;
        window.Show(_currentPage);
        window.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () => window._scroller.ChangeView(null, offset, null, disableAnimation: true));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    /// <summary>A settings card with the control below its label, for wide controls.</summary>
    private static void Stacked(StackPanel panel, string label, string? help, FrameworkElement control)
    {
        var card = new StackPanel
        {
            Padding = new Thickness(16, 12, 16, 12),
            Spacing = 8,
            CornerRadius = new CornerRadius(6),
            Background = ThemeBrush("CardBackgroundFillColorDefaultBrush"),
        };
        card.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["BodyTextBlockStyle"] });
        if (help is not null) card.Children.Add(Caption(help));
        control.HorizontalAlignment = HorizontalAlignment.Left;
        card.Children.Add(control);
        panel.Children.Add(card);
    }

    private static string Percent(int value) => value.ToString(CultureInfo.CurrentCulture) + "%";

    private static string Ems(double value) => value == 0 ? "None" : value.ToString("0.##", CultureInfo.CurrentCulture) + " em";

    private static ToggleSwitch Switch(bool on, string name, Action<bool> set)
    {
        var toggle = new ToggleSwitch { IsOn = on, OnContent = string.Empty, OffContent = string.Empty, MinWidth = 0 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, name);
        toggle.Toggled += (_, _) =>
        {
            set(toggle.IsOn);
            Settings.Apply();
        };
        return toggle;
    }

    // ---- Appearance › Display ----

    private static void BuildInterfaceScale(StackPanel panel)
    {
        var zoom = Choice(AppSettings.ZoomOptions.Select(value => (value.ToString(CultureInfo.InvariantCulture), Percent(value))), AppSettings.ValidatedScale(Settings.InterfaceZoom).ToString(CultureInfo.InvariantCulture),
            value => Settings.InterfaceZoom = int.Parse(value, CultureInfo.InvariantCulture));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(zoom, "Interface zoom");
        Row(panel, "Interface zoom", "Resize navigation, lists and controls on this PC. Note content uses its own size.", zoom);
        var text = Choice(AppSettings.ZoomOptions.Select(value => (value.ToString(CultureInfo.InvariantCulture), Percent(value))), AppSettings.ValidatedScale(Settings.InterfaceTextSize).ToString(CultureInfo.InvariantCulture),
            value => Settings.InterfaceTextSize = int.Parse(value, CultureInfo.InvariantCulture));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(text, "Interface text");
        Row(panel, "Interface text", "Resize text in navigation, lists, panes and settings without changing button or control sizes. Note content uses its own size.", text);
    }

    // ---- Appearance › Custom colours (MacThemeSettingsView) ----

    /// <summary>Which palette the colour editor shows; starts on the one in use.</summary>
    private static bool? _editingDark;

    private static bool CurrentlyDark => Settings.Appearance switch
    {
        "dark" => true,
        "light" => false,
        _ => new Windows.UI.ViewManagement.UISettings().GetColorValue(Windows.UI.ViewManagement.UIColorType.Background) is var background && background.R + background.G + background.B < 384,
    };

    private static void BuildColourEditor(StackPanel panel)
    {
        var dark = _editingDark ??= CurrentlyDark;
        Header(panel, "Custom colours");
        panel.Children.Add(Caption("Light and dark palettes are separate. Loading a preset or saved theme selects its matching appearance. Changes apply to all Zerus windows."));
        var issue = Caption(string.Empty);
        issue.Foreground = new SolidColorBrush(Microsoft.UI.Colors.IndianRed);
        void Perform(Action action)
        {
            try
            {
                action();
                Refresh();
            }
            catch (ThemeLibrary.ThemeException error)
            {
                issue.Text = error.Message;
            }
        }

        var which = Segmented([("light", "Light"), ("dark", "Dark")], dark ? "dark" : "light", value => _editingDark = value == "dark");
        which.SelectionChanged += (_, _) =>
        {
            if (_editingDark != dark) Refresh();
        };
        Stacked(panel, "Palette", ThemeLibrary.Palette(dark) is null ? "Using the Windows colours." : "Custom colours in use.", which);

        var presets = new MenuFlyout();
        foreach (var (presetName, palette) in ThemePresets.All)
        {
            var item = new MenuFlyoutItem { Text = presetName };
            item.Click += (_, _) => Perform(() => _editingDark = ThemeLibrary.Load(palette, dark));
            presets.Items.Add(item);
        }
        var load = new DropDownButton { Content = "Load preset", Flyout = presets };
        var reset = new Button { Content = "Use Windows defaults" };
        reset.Click += (_, _) => Perform(() => ThemeLibrary.Reset(dark));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(load);
        actions.Children.Add(reset);
        Stacked(panel, "Presets", "Presets also select light or dark appearance.", actions);

        var effective = ThemeLibrary.Effective(dark);
        foreach (var (role, title) in ThemePresets.Roles)
        {
            Row(panel, title, null, ColourField(dark, role, title, effective[role], issue, Perform));
        }

        // Saved themes (MacThemePreferences.saved).
        var name = new TextBox { PlaceholderText = "Theme name", MinWidth = 200 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(name, "Theme name");
        var save = new Button { Content = "Save palette" };
        name.TextChanged += (_, _) => save.Content = ThemeLibrary.Exists(name.Text) ? "Update palette" : "Save palette";
        save.Click += (_, _) => Perform(() => ThemeLibrary.Save(name.Text, ThemeLibrary.Effective(dark), replacing: ThemeLibrary.Exists(name.Text)));
        var saving = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        saving.Children.Add(name);
        saving.Children.Add(save);
        Stacked(panel, "Save as theme", "Saves the palette shown above under a name, on this PC.", saving);
        foreach (var theme in ThemeLibrary.Saved)
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var swatches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            foreach (var role in (string[])["accent", "link", "editorBg", "text"])
            {
                if (ThemePresets.Color(theme.Palette, role) is { } color)
                {
                    swatches.Children.Add(new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Background = new SolidColorBrush(color), BorderThickness = new Thickness(1), BorderBrush = ThemeBrush("ControlStrokeColorDefaultBrush") });
                }
            }
            var apply = new Button { Content = "Load" };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(apply, "Load " + theme.Name);
            apply.Click += (_, _) => Perform(() => _editingDark = ThemeLibrary.Load(theme.Palette, dark));
            var delete = new Button { Content = "Delete" };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(delete, "Delete " + theme.Name);
            delete.Click += (_, _) => Perform(() => ThemeLibrary.Delete(theme.Name));
            buttons.Children.Add(swatches);
            buttons.Children.Add(apply);
            buttons.Children.Add(delete);
            Row(panel, theme.Name, null, buttons);
        }
        panel.Children.Add(issue);
    }

    /// <summary>A swatch that opens a colour picker, and the #RRGGBB text.
    /// Incomplete text resets when the field loses focus.</summary>
    private static StackPanel ColourField(bool dark, string role, string title, string hex, TextBlock issue, Action<Action> perform)
    {
        var color = ThemePresets.Color(new() { [role] = hex }, role) ?? Microsoft.UI.Colors.Gray;
        var picker = new ColorPicker
        {
            Color = color,
            IsAlphaEnabled = false,
            IsMoreButtonVisible = false,
            IsColorChannelTextInputVisible = false,
            IsHexInputVisible = true,
        };
        var flyout = new Flyout { Content = picker };
        flyout.Closed += (_, _) =>
        {
            var chosen = ThemeLibrary.Hex(picker.Color);
            if (chosen != hex) perform(() => ThemeLibrary.SetRole(dark, role, chosen));
        };
        var swatch = new Button
        {
            Width = 36,
            Height = 28,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(color),
            Flyout = flyout,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(swatch, "Choose " + title + " colour");
        var text = new TextBox { Text = hex, Width = 110, FontFamily = new FontFamily("Consolas") };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(text, title);
        void Commit()
        {
            if (text.Text.Trim() == hex) return;
            if (ThemePresets.Hex(text.Text) is null)
            {
                issue.Text = $"Enter #RGB or #RRGGBB for {title}.";
                text.Text = hex;
                return;
            }
            perform(() => ThemeLibrary.SetRole(dark, role, text.Text));
        }
        text.LostFocus += (_, _) => Commit();
        // A complete #RRGGBB applies while typing (macOS), without rebuilding the page.
        text.TextChanged += (_, _) =>
        {
            var value = text.Text.Trim();
            if (value.Length != 7 || ThemePresets.Hex(value) is not { } valid || valid == hex) return;
            try
            {
                ThemeLibrary.SetRole(dark, role, valid);
                hex = valid;
                swatch.Background = new SolidColorBrush(ThemePresets.Color(new() { [role] = valid }, role) ?? Microsoft.UI.Colors.Gray);
                issue.Text = string.Empty;
            }
            catch (ThemeLibrary.ThemeException error)
            {
                issue.Text = error.Message;
            }
        };
        text.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                e.Handled = true;
                Commit();
            }
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(swatch);
        row.Children.Add(text);
        return row;
    }

    // ---- Editor › Typography (MacTypography) ----

    private static void BuildSpacingPreset(StackPanel panel)
    {
        var options = AppSettings.SpacingPresets.Select(preset => (preset.Key, preset.Title)).ToList();
        var current = Settings.SpacingPreset;
        if (current == "custom") options.Add(("custom", "Custom"));
        var group = Segmented([.. options], current, value =>
        {
            if (AppSettings.SpacingPresets.FirstOrDefault(preset => preset.Key == value) is { Key: not null } preset)
            {
                Settings.LineHeight = preset.LineHeight;
                Settings.ParagraphSpacing = preset.ParagraphSpacing;
            }
        });
        group.SelectionChanged += (_, _) => Refresh();
        Stacked(panel, "Spacing", "Presets set line height and paragraph spacing together. Adjust either one for a custom mix.", group);
    }

    private static void BuildAdvancedTypography(StackPanel panel)
    {
        Header(panel, "Advanced typography");
        Row(panel, "Text alignment", null, Segmented([("left", "Left"), ("justified", "Justified")], Settings.NoteJustified ? "justified" : "left", value => Settings.NoteJustified = value == "justified"));
        Row(panel, "Hyphenation", "Not available on Windows: WinUI text has no automatic hyphenation. The macOS setting is kept on that Mac.", Caption("Unavailable"));
        Row(panel, "First-line indent", "Indent the first line of body paragraphs, book style. Lists, quotes and headings keep their own indents.",
            Choice(AppSettings.FirstLineIndents.Select(value => (Key(value), Ems(value))), Key(Nearest(Settings.NoteFirstLineIndent, AppSettings.FirstLineIndents)),
                value => Settings.NoteFirstLineIndent = double.Parse(value, CultureInfo.InvariantCulture)));
        Row(panel, "Space above headings", "Extra space before each heading, on top of the previous paragraph's spacing.",
            Choice(AppSettings.HeadingSpacings.Select(value => (Key(value), Ems(value))), Key(Nearest(Settings.NoteHeadingSpacing, AppSettings.HeadingSpacings)),
                value => Settings.NoteHeadingSpacing = double.Parse(value, CultureInfo.InvariantCulture)));
        Row(panel, "Tight lists", "Keep list items close together instead of using paragraph spacing.",
            Switch(Settings.NoteTightLists, "Tight lists", on => Settings.NoteTightLists = on));
        var reset = new Button { Content = "Reset typography" };
        reset.Click += (_, _) =>
        {
            Settings.ResetTypography();
            Settings.Apply();
            Refresh();
        };
        Row(panel, "Defaults", "Font, line height, paragraph spacing and the settings above.", reset);
    }

    // ---- General › Files (MacDesktopFileOpen) ----

    private static void BuildFileAssociation(StackPanel panel)
    {
        Header(panel, "Files");
        var state = FileAssociation.Current();
        var status = Caption(state switch
        {
            FileAssociation.State.Registered => "Zerus is in the “Open with” list for .md and .markdown files.",
            FileAssociation.State.OtherCopy => "Another copy of Zerus is registered. Register this one to open files with it.",
            FileAssociation.State.Unavailable => "File associations aren't changed during UI tests.",
            _ => "Not registered.",
        });
        var register = new Button { Content = state == FileAssociation.State.Registered ? "Choose default app…" : "Register", IsEnabled = state != FileAssociation.State.Unavailable };
        register.Click += (_, _) =>
        {
            try
            {
                if (FileAssociation.Current() != FileAssociation.State.Registered)
                {
                    FileAssociation.Register();
                }
                FileAssociation.OpenDefaultApps();
                Refresh();
            }
            catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException or InvalidOperationException)
            {
                status.Text = error.Message;
            }
        };
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        controls.Children.Add(register);
        if (state is FileAssociation.State.Registered or FileAssociation.State.OtherCopy)
        {
            var remove = new Button { Content = "Remove" };
            remove.Click += (_, _) =>
            {
                try
                {
                    FileAssociation.Unregister();
                    Refresh();
                }
                catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException or InvalidOperationException)
                {
                    status.Text = error.Message;
                }
            };
            controls.Children.Add(remove);
        }
        Stacked(panel, "Open .md files with Zerus", "Adds Zerus to File Explorer's “Open with” for Markdown files (for your account only). Windows asks you to confirm the default app. A note inside a vault opens in that vault; any other file opens as an external note.", controls);
        panel.Children.Add(status);
    }

    // ---- CLI & agents › Prepare note metadata (MacCLISetupView) ----

    private static void BuildCliMetadata(StackPanel panel, string root)
    {
        Header(panel, "Prepare note metadata");
        panel.Children.Add(Caption("Give notes stable IDs and update older reserved metadata. Review every changed note before applying. Note text and other properties stay in place. Invalid, duplicate or noncanonical IDs block preparation. Open drafts are saved first; conflicts and retained recovery drafts must be resolved."));
        var result = Caption(string.Empty);
        var review = new Button { Content = "Review metadata changes…" };
        review.Click += async (_, _) =>
        {
            if (_open is null) return;
            review.IsEnabled = false;
            result.Text = "Reviewing…";
            try
            {
                // MacWorkspace.cliSetupHeld: open drafts are saved first; busy
                // windows and unresolved conflicts refuse setup.
                if (await MainWindow.SaveForCliSetupAsync(root) is { } held)
                {
                    result.Text = held;
                    return;
                }
                var prepared = await Task.Run(() => Zerus.Core.CliMetadata.Prepare(root));
                result.Text = string.Empty;
                if (await ShowMetadataReviewAsync(prepared))
                {
                    if (await MainWindow.SaveForCliSetupAsync(root) is { } heldAgain)
                    {
                        result.Text = heldAgain;
                        return;
                    }
                    await Task.Run(() => Zerus.Core.CliMetadata.Apply(prepared));
                    result.Text = "CLI note metadata prepared.";
                    MetadataApplied?.Invoke(root);
                }
            }
            catch (Exception error) when (error is Zerus.Core.NoteOperationException or Zerus.Core.VaultException or Zerus.Core.MetadataException or IOException or UnauthorizedAccessException)
            {
                result.Text = error.Message;
            }
            finally
            {
                review.IsEnabled = true;
            }
        };
        Row(panel, "Metadata", "Marks this vault as using stable CLI note IDs (.zerus/vault.json).", review);
        panel.Children.Add(result);
    }

    /// <summary>Raised after CLI metadata was applied, so windows reload the vault.</summary>
    public static Action<string>? MetadataApplied { get; set; }

    /// <summary>MacCLIMetadataReviewView: counts, issues and each changed note's diff.</summary>
    private static async Task<bool> ShowMetadataReviewAsync(Zerus.Core.CliMetadataReview review)
    {
        if (_open?.Content?.XamlRoot is not { } root) return false;
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(new TextBlock
        {
            Text = $"{review.NoteChanges.Count} of {review.NotesScanned} notes change · {review.IdsAdded} IDs added · {review.KeysRenamed} legacy keys renamed.",
            TextWrapping = TextWrapping.Wrap,
        });
        content.Children.Add(Caption("Marks this vault as using stable CLI note IDs. Other metadata and note bodies are preserved."));
        foreach (var issue in review.Issues)
        {
            content.Children.Add(new TextBlock { Text = issue, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Microsoft.UI.Colors.IndianRed), IsTextSelectionEnabled = true });
        }
        foreach (var change in review.NoteChanges.Take(200))
        {
            content.Children.Add(new Expander
            {
                Header = change.Path,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = Difference(change.Before, change.After),
            });
        }
        if (review.NoteChanges.Count > 200)
        {
            content.Children.Add(Caption($"…and {review.NoteChanges.Count - 200} more notes."));
        }
        if (review.ManifestChanges)
        {
            content.Children.Add(new Expander
            {
                Header = "Vault identity and CLI readiness",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = Difference(review.ManifestBefore ?? string.Empty, review.ManifestAfter),
            });
        }
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = WindowDark ? ElementTheme.Dark : ElementTheme.Light,
            Title = "Review CLI metadata",
            Content = new ScrollViewer { Content = content, MaxHeight = 460 },
            PrimaryButtonText = "Apply reviewed metadata",
            CloseButtonText = "Cancel",
            IsPrimaryButtonEnabled = review.CanApply && (review.NoteChanges.Count > 0 || review.ManifestChanges),
            DefaultButton = ContentDialogButton.Close,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 760.0;
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    /// <summary>Changed lines only: removed in red with "−", added in green with "+".</summary>
    private static StackPanel Difference(string before, string after)
    {
        var old = before.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var now = after.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var lines = new StackPanel();
        var start = 0;
        while (start < old.Length && start < now.Length && old[start] == now[start]) start++;
        var endOld = old.Length - 1;
        var endNew = now.Length - 1;
        while (endOld >= start && endNew >= start && old[endOld] == now[endNew])
        {
            endOld--;
            endNew--;
        }
        TextBlock Line(string prefix, string text, Windows.UI.Color? color) => new()
        {
            Text = prefix + text,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Foreground = color is { } value ? new SolidColorBrush(value) : ThemeBrush("TextFillColorSecondaryBrush"),
        };
        for (var i = Math.Max(0, start - 2); i < start; i++) lines.Children.Add(Line("  ", old[i], null));
        for (var i = start; i <= endOld; i++) lines.Children.Add(Line("− ", old[i], Windows.UI.Color.FromArgb(255, 0xC4, 0x2B, 0x1C)));
        for (var i = start; i <= endNew; i++) lines.Children.Add(Line("+ ", now[i], Windows.UI.Color.FromArgb(255, 0x10, 0x7C, 0x10)));
        return lines;
    }
}
