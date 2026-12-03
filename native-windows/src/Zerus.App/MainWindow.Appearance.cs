using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zerus.App.Editor;
using Zerus.App.Models;

namespace Zerus.App;

/// <summary>Applies the Appearance and Editor settings to this window.</summary>
public sealed partial class MainWindow
{
    private static readonly string[] SidebarTextKeys =
    [
        "TextFillColorPrimaryBrush", "TextFillColorSecondaryBrush", "TextFillColorTertiaryBrush",
        "ListViewItemForeground", "ListViewItemForegroundPointerOver", "ListViewItemForegroundSelected",
        "ListViewItemForegroundSelectedPointerOver", "ListViewItemForegroundPressed",
        "ButtonForeground", "ButtonForegroundPointerOver", "ButtonForegroundPressed",
    ];

    private static readonly string[] AccentKeys =
    [
        "AccentFillColorDefaultBrush", "AccentFillColorSecondaryBrush", "AccentFillColorTertiaryBrush",
        "ListViewItemSelectionIndicatorBrush", "ListViewItemSelectionIndicatorPointerOverBrush", "ListViewItemSelectionIndicatorPressedBrush",
    ];

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        SettingsWindow.Vault = () => _library is { } library ? (library.Root, library.FolderPaths()) : null;
        // CLI metadata preparation rewrote notes: every window on that vault re-reads them.
        SettingsWindow.MetadataApplied = root =>
        {
            foreach (var window in App.OpenWindows.OfType<MainWindow>().Where(window => window._library is { } open && string.Equals(open.Root, root, StringComparison.OrdinalIgnoreCase)))
            {
                window._watcher?.Signal();
            }
        };
        SettingsWindow.ShowSingle();
    }

    /// <summary>Why settings.json couldn't be used at launch (AppSettings.LoadIssue).</summary>
    private string? _settingsIssue;

    private void ShowSettingsIssue(bool keep = false)
    {
        if (_settingsIssue is not { } issue) return;
        ShowStatus(InfoBarSeverity.Warning, "Settings couldn't be read", issue);
        if (!keep) _settingsIssue = null;
    }

    /// <summary>True while a window showing <paramref name="root"/> is opening
    /// another vault (its library, which Settings reads, is about to change)
    /// or is busy with a vault operation or closing (<see cref="WindowBusy"/>).</summary>
    internal static bool IsVaultBusy(string root) =>
        App.OpenWindows.OfType<MainWindow>().Any(window => (window.Loading.IsActive || window.WindowBusy)
            && window._library is { } library && string.Equals(library.Root, root, StringComparison.OrdinalIgnoreCase));

    /// <summary>Ctrl+, (also ZERUS_TEST_SIDEBAR=shortcut-settings).</summary>
    private void OpenSettingsShortcut() => Settings_Click(this, new RoutedEventArgs());

    private void InitializePreferences()
    {
        // Window-wide (on the content root, not the sidebar's Settings button,
        // which is collapsed with the sidebar): Ctrl+, like Settings on macOS (⌘,).
        if (Content is UIElement shortcutRoot)
        {
            var settings = new Microsoft.UI.Xaml.Input.KeyboardAccelerator
            {
                Modifiers = Windows.System.VirtualKeyModifiers.Control,
                Key = (Windows.System.VirtualKey)188, // VK_OEM_COMMA
            };
            settings.Invoked += (_, args) =>
            {
                args.Handled = true;
                OpenSettingsShortcut();
            };
            shortcutRoot.KeyboardAccelerators.Add(settings);
        }
        // Shown now (welcome screen) and again once the vault is shown, whose
        // status reset would otherwise hide it (ShowSettingsIssue from VaultOpened).
        _settingsIssue = AppSettings.TakeLoadIssue();
        ShowSettingsIssue(keep: true);
        AppSettings.Changed += OnPreferencesChanged;
        Closed += (_, _) => AppSettings.Changed -= OnPreferencesChanged;
        // Interface zoom scales everything below the drawn title bar (row 0).
        if (Content is Grid layout)
        {
            InterfaceScale.AttachZoom(layout, firstRow: 1);
        }
        if (Content is FrameworkElement root)
        {
            // ApplyPalette re-toggles RequestedTheme, which raises ActualThemeChanged
            // again asynchronously; only a real theme change re-applies the palette.
            var lastTheme = root.ActualTheme;
            root.ActualThemeChanged += (_, _) =>
            {
                if (root.ActualTheme == lastTheme) return;
                lastTheme = root.ActualTheme;
                ApplyPalette();
            };
        }
        ApplyAppearance();
    }

    private void OnPreferencesChanged(object? sender, EventArgs e)
    {
        ApplyAppearance();
        Editor.ApplyPreferences();
        RefreshSidebar(selectKey: null);
        RefreshNotes(selectPath: (NoteList.SelectedItem as NoteItem)?.Note.Path);
    }

    private void ApplyAppearance()
    {
        if (Content is not FrameworkElement root)
        {
            return;
        }
        var requested = AppSettings.Current.Appearance switch
        {
            "light" => ElementTheme.Light,
            "dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        if (root.RequestedTheme != requested)
        {
            root.RequestedTheme = requested;
        }
        ApplyPalette();
    }

    /// <summary>Applies the light or dark palette (macOS colour roles) as
    /// resource overrides on each pane, or clears them for system colours.</summary>
    private bool _applyingPalette;

    private void ApplyPalette()
    {
        if (Content is not FrameworkElement root || _applyingPalette)
        {
            return;
        }
        _applyingPalette = true;
        try
        {
            ApplyPalette(root);
        }
        finally
        {
            _applyingPalette = false;
        }
    }

    private void ApplyPalette(FrameworkElement root)
    {
        // ActualTheme lags behind a RequestedTheme change, so decide from the setting.
        var dark = AppSettings.Current.Appearance switch
        {
            "dark" => true,
            "light" => false,
            _ => SystemIsDark(),
        };
        var palette = dark ? AppSettings.Current.DarkPalette : AppSettings.Current.LightPalette;
        EditorStyle.Palette = palette;
        EditorStyle.Dark = dark;

        Set(root.Resources, AccentKeys, ThemePresets.Color(palette, "accent"));
        Set(SidebarPane.Resources, SidebarTextKeys, ThemePresets.Color(palette, "sidebarFg"));
        SidebarPane.Background = Brush(ThemePresets.Color(palette, "sidebarBg"));
        Set(ListPane.Resources, ["TextFillColorPrimaryBrush"], ThemePresets.Color(palette, "text"));
        // LayerFillColorDefault: #80FFFFFF light, #4C3A3A3A dark (application
        // resources would follow the Windows theme instead of this window's).
        var layer = dark ? Windows.UI.Color.FromArgb(0x4C, 0x3A, 0x3A, 0x3A) : Windows.UI.Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF);
        ListPane.Background = Brush(ThemePresets.Color(palette, "surface")) ?? new SolidColorBrush(layer);
        EditorPane.Background = Brush(ThemePresets.Color(palette, "editorBg")) ?? new SolidColorBrush(layer);

        // Caption buttons do not follow the app theme when the content extends into the title bar.
        var foreground = dark ? Colors.White : Colors.Black;
        AppWindow.TitleBar.ButtonForegroundColor = foreground;
        AppWindow.TitleBar.ButtonHoverForegroundColor = foreground;
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

        // Theme resources are resolved when controls load; re-toggling the
        // theme makes existing controls pick up the overrides.
        var requested = root.RequestedTheme;
        root.RequestedTheme = dark ? ElementTheme.Light : ElementTheme.Dark;
        root.RequestedTheme = requested;
        Editor.ApplyPreferences();
    }

    private static bool SystemIsDark()
    {
        var background = new Windows.UI.ViewManagement.UISettings().GetColorValue(Windows.UI.ViewManagement.UIColorType.Background);
        return background.R + background.G + background.B < 384;
    }

    private static SolidColorBrush? Brush(Windows.UI.Color? color) => color is { } value ? new SolidColorBrush(value) : null;

    private static void Set(ResourceDictionary resources, string[] keys, Windows.UI.Color? color)
    {
        foreach (var key in keys)
        {
            if (color is { } value)
            {
                resources[key] = new SolidColorBrush(value);
            }
            else
            {
                resources.Remove(key);
            }
        }
    }
}
