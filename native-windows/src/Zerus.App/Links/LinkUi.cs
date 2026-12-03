using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Zerus.App.Links;

/// <summary>
/// Shared plumbing for the Links, Files and External notes views: this
/// device's private data folder, file pickers (scriptable under UI
/// automation so tests never show a picker), dialogs and small controls.
/// </summary>
internal static class LinkUi
{
    /// <summary>
    /// Device-local data for file mappings, external notes and preview
    /// choices: <c>%LOCALAPPDATA%\Zerus\WinUI</c>. Under automation it is
    /// <c>ZERUS_DEVICE_DIR</c>, else a folder beside <c>ZERUS_SETTINGS_PATH</c>,
    /// else a temporary folder, so tests never touch real data.
    /// </summary>
    public static string DeviceDirectory
    {
        get
        {
            if (App.Automation)
            {
                if (Environment.GetEnvironmentVariable("ZERUS_DEVICE_DIR") is { Length: > 0 } device) return device;
                if (Environment.GetEnvironmentVariable("ZERUS_SETTINGS_PATH") is { Length: > 0 } settings) return settings + ".device";
                return Path.Combine(Path.GetTempPath(), "Zerus-WinUI-automation");
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zerus", "WinUI");
        }
    }

    /// <summary>External notes' private list, drafts and pending moves.</summary>
    public static string ExternalDirectory => Path.Combine(DeviceDirectory, "ExternalNotes");

    /// <summary>A file to open. Under automation, <c>ZERUS_TEST_PICK_FILE</c>
    /// (consumed once per path in a <c>|</c>-separated list) replaces the picker.</summary>
    public static async Task<string?> PickFileAsync(Microsoft.UI.WindowId window, params string[] extensions)
    {
        if (App.Automation) return Scripted("ZERUS_TEST_PICK_FILE");
        var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(window);
        foreach (var extension in extensions) picker.FileTypeFilter.Add(extension);
        return (await picker.PickSingleFileAsync())?.Path;
    }

    public static async Task<string?> PickFolderAsync(Microsoft.UI.WindowId window)
    {
        if (App.Automation) return Scripted("ZERUS_TEST_PICK_FOLDER");
        var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(window);
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    public static async Task<string?> PickSaveFileAsync(Microsoft.UI.WindowId window, string suggestedName, string label, string extension)
    {
        if (App.Automation) return Scripted("ZERUS_TEST_SAVE_FILE");
        var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(window) { SuggestedFileName = suggestedName };
        picker.FileTypeChoices.Add(label, [extension]);
        return (await picker.PickSaveFileAsync())?.Path;
    }

    private static readonly Dictionary<string, int> ScriptedUse = new(StringComparer.Ordinal);

    private static string? Scripted(string variable)
    {
        if (Environment.GetEnvironmentVariable(variable) is not { Length: > 0 } value) return null;
        var parts = value.Split('|');
        var index = ScriptedUse.GetValueOrDefault(variable);
        ScriptedUse[variable] = index + 1;
        return parts[Math.Min(index, parts.Length - 1)];
    }

    public static void CopyText(string text)
    {
        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetText(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
    }

    public static void ShowInExplorer(string path) =>
        System.Diagnostics.Process.Start("explorer.exe", Directory.Exists(path) ? $"\"{path}\"" : $"/select,\"{path}\"")?.Dispose();

    /// <summary>Opens a file in its default app.</summary>
    public static async Task<bool> OpenWithDefaultAppAsync(string path)
    {
        try
        {
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            return await Windows.System.Launcher.LaunchFileAsync(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            App.Log(error);
            return false;
        }
    }

    public static async Task OpenInBrowserAsync(string address)
    {
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            await Windows.System.Launcher.LaunchUriAsync(uri);
        }
    }

    public static Style Style(string key) => (Style)Application.Current.Resources[key];

    public static TextBlock Caption(string text, double opacity = 0.7) => new()
    {
        Text = text,
        Style = Style("CaptionTextBlockStyle"),
        Opacity = opacity,
        TextWrapping = TextWrapping.Wrap,
    };

    public static TextBlock Heading(string text) => new() { Text = text, Style = Style("SubtitleTextBlockStyle") };

    public static Button Button(string text, Action click, string? automationName = null, bool accent = false)
    {
        var button = new Button { Content = text };
        if (accent) button.Style = Style("AccentButtonStyle");
        if (automationName is not null) Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, automationName);
        button.Click += (_, _) => click();
        return button;
    }

    public static Button IconButton(string glyph, string name, Action click)
    {
        var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 14 }, Padding = new Thickness(8, 6, 8, 6) };
        ToolTipService.SetToolTip(button, name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    public static MenuFlyoutItem MenuItem(string text, string glyph, Action click, bool enabled = true)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
        item.Click += (_, _) => click();
        return item;
    }

    /// <summary>A list row: bold title plus secondary lines.</summary>
    public static ListViewItem Row(string title, string subtitle, object tag, string? glyph = null)
    {
        var text = new StackPanel { Spacing = 2, Padding = new Thickness(2, 8, 2, 8) };
        text.Children.Add(new TextBlock { Text = title, Style = Style("BodyStrongTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock
        {
            Text = subtitle,
            Style = Style("CaptionTextBlockStyle"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = global::Zerus.App.Editor.BlockRow.Brush("TextFillColorSecondaryBrush"),
        });
        UIElement content = text;
        if (glyph is not null)
        {
            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.Children.Add(new FontIcon { Glyph = glyph, FontSize = 16, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.75 });
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            content = grid;
        }
        var item = new ListViewItem { Content = content, Tag = tag };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, title);
        return item;
    }

    /// <summary>Shows a dialog and returns whether the primary button was chosen.</summary>
    public static async Task<bool> ConfirmAsync(XamlRoot root, string title, string message, string primary)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = primary,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    /// <summary>Asks for one line of text; null when cancelled.</summary>
    public static async Task<string?> PromptAsync(XamlRoot root, string title, string label, string initial, string primary, string? note = null)
    {
        var box = new TextBox { Header = label, Text = initial, MinWidth = 380 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, label);
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(box);
        if (note is not null) panel.Children.Add(Caption(note));
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = panel,
            PrimaryButtonText = primary,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.PrimaryButtonClick += (_, args) => args.Cancel = box.Text.Trim().Length == 0;
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? box.Text : null;
    }

    public static Brush Brush(string key) => global::Zerus.App.Editor.BlockRow.Brush(key);

    public static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} bytes",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.##} GB",
    };

    /// <summary>A device-local JSON string map (preview choices and the like).</summary>
    public static Dictionary<string, string> ReadMap(string name)
    {
        try
        {
            var path = Path.Combine(DeviceDirectory, name);
            if (!File.Exists(path)) return new(StringComparer.Ordinal);
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(path));
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind == System.Text.Json.JsonValueKind.String) map[property.Name] = property.Value.GetString()!;
            }
            return map;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return new(StringComparer.Ordinal);
        }
    }

    public static void WriteMap(string name, Dictionary<string, string> map)
    {
        try
        {
            Directory.CreateDirectory(DeviceDirectory);
            using var stream = new MemoryStream();
            using (var writer = new System.Text.Json.Utf8JsonWriter(stream, new System.Text.Json.JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                foreach (var (key, value) in map.OrderBy(pair => pair.Key, StringComparer.Ordinal)) writer.WriteString(key, value);
                writer.WriteEndObject();
            }
            var target = Path.Combine(DeviceDirectory, name);
            var temporary = target + ".tmp";
            File.WriteAllBytes(temporary, stream.ToArray());
            File.Move(temporary, target, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            App.Log(error);
        }
    }

    /// <summary>A vault-relative path as a full path.</summary>
    public static string Full(string root, string relative) => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UIElement, Panel> Hosts = new();

    /// <summary>Adds an element that moves between containers (the note pane
    /// and editor), first removing it from the panel that last hosted it.</summary>
    public static void AddTo(Panel panel, UIElement child)
    {
        if (Hosts.TryGetValue(child, out var previous)) previous.Children.Remove(child);
        if (child is FrameworkElement { Parent: Panel parent }) parent.Children.Remove(child);
        panel.Children.Add(child);
        Hosts.AddOrUpdate(child, panel);
    }

    public static void Launch(string address) => Fire(OpenInBrowserAsync(address));

    /// <summary>Runs a UI task without awaiting it, logging (not losing) its failure.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031", Justification = "Fire-and-forget UI work: failures are logged instead of being lost.")]
    public static async void Fire(Task? task)
    {
        if (task is null) return;
        try
        {
            await task;
        }
        catch (Exception error)
        {
            App.Log(error);
        }
    }

    public static readonly System.Text.UTF8Encoding Utf8 = new(false);

    public static string Hash(string text) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..32];
}
