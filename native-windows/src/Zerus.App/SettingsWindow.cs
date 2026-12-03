using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zerus.App.Models;

namespace Zerus.App;

/// <summary>
/// Settings, organised like the macOS Settings window (General, Appearance,
/// Editor). Everything here is a per-device preference stored in
/// <see cref="AppSettings"/>; changes apply immediately.
/// </summary>
internal sealed partial class SettingsWindow : Window
{
    private static SettingsWindow? _open;
    private readonly Frame _page = new();
    private readonly ScrollViewer _scroller = new() { Padding = new Thickness(32, 24, 32, 32) };

    private SettingsWindow()
    {
        Title = "Zerus Settings";
        SystemBackdrop = new MicaBackdrop();
        // AppWindow sizes are physical pixels: scale the logical size by the display scale.
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(860 * scale), (int)(720 * scale)));
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Zerus.ico"));
        var navigation = new NavigationView
        {
            PaneDisplayMode = NavigationViewPaneDisplayMode.Left,
            IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
            IsSettingsVisible = false,
            OpenPaneLength = 200,
            IsPaneToggleButtonVisible = false,
            Content = _scroller,
        };
        foreach (var (name, glyph) in new[] { ("General", ""), ("Appearance", ""), ("Editor", ""), ("New notes", ""), ("Properties pane", ""), ("Maintenance", ""), ("Version history", ""), ("Recovery copies", ""), ("On-device AI", ""), ("CLI & agents", "") })
        {
            navigation.MenuItems.Add(new NavigationViewItem { Content = name, Tag = name, Icon = new FontIcon { Glyph = glyph } });
        }
        navigation.SelectionChanged += (_, args) => Show((args.SelectedItem as NavigationViewItem)?.Tag as string ?? "General");
        navigation.SelectedItem = navigation.MenuItems[0];
        _navigation = navigation;
        // Interface zoom scales the whole settings window (no drawn title bar here).
        Content = InterfaceScale.Host(navigation);
        ApplyTheme();
        _themedDark = WindowDark;
        _scroller.LayoutUpdated += RethemePage;
        AppSettings.Changed += OnSettingsChanged;
        Closed += (_, _) =>
        {
            AppSettings.Changed -= OnSettingsChanged;
            _open = null;
        };
    }

    public static void ShowSingle()
    {
        _open ??= new SettingsWindow();
        if (App.Automation)
        {
            _open.AppWindow.Show(activateWindow: false);
        }
        else
        {
            _open.Activate();
        }
    }

    private static AppSettings Settings => AppSettings.Current;

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        ApplyTheme();
        RefreshThemedPage();
    }

    private void ApplyTheme()
    {
        if (Content is FrameworkElement root)
        {
            root.RequestedTheme = Settings.Appearance switch { "light" => ElementTheme.Light, "dark" => ElementTheme.Dark, _ => ElementTheme.Default };
        }
    }

    private void Show(string page)
    {
        _currentPage = page;
        var panel = new StackPanel { Spacing = 6, MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
        try
        {
            switch (page)
            {
                case "Appearance": BuildAppearance(panel); break;
                case "Editor": BuildEditor(panel); break;
                case "New notes": BuildNewNotes(panel); break;
                case "Properties pane": BuildPropertiesPane(panel); break;
                case "Maintenance": BuildMaintenance(panel); break;
                case "Version history": BuildVersionHistory(panel); break;
                case "Recovery copies": BuildRecoveryCopies(panel); break;
                case "On-device AI": BuildOnDeviceAI(panel); break;
                case "CLI & agents": BuildCli(panel); break;
                default: BuildGeneral(panel); break;
            }
        }
        catch (Exception error)
        {
            App.Log(error);
            panel.Children.Add(Caption("This page couldn't be shown: " + error.Message));
        }
        _scroller.Content = panel;
    }

    // ---- Pages ----

    private static void BuildGeneral(StackPanel panel)
    {
        Header(panel, "Format");
        Row(panel, "Date format", "Used for date and completion date fields on this PC.",
            Choice(AppSettings.DateFormats.Select(format => (format, $"{format} · {Day(format)}")), Settings.DateFormat, value => Settings.DateFormat = value));
        Header(panel, "Notes");
        Row(panel, "Default sort", "Used by note lists that have no sort of their own.",
            Choice(AppSettings.NoteSorts.Select(sort => (sort, sort)), Settings.DefaultSort, value =>
            {
                var previous = Settings.DefaultSort;
                Settings.DefaultSort = value;
                // Open lists showing the old default follow the new one (Apply then refreshes them).
                MainWindow.AdoptPreferredSort(previous);
            }));
        BuildFileAssociation(panel);
        Header(panel, "Import");
        // Applying can switch the theme, which rebuilds this page: the result survives in _importStatus.
        var importResult = Caption(_importStatus ?? string.Empty);
        var import = new Button { Content = "Import Desktop Settings…" };
        import.Click += async (_, _) =>
        {
            if (_open is null) return;
            _importStatus = null;
            // UI tests name the export instead of using the picker.
            var path = App.Automation ? Environment.GetEnvironmentVariable("ZERUS_TEST_IMPORT_FILE") : null;
            if (path is not { Length: > 0 })
            {
                var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(_open.AppWindow.Id);
                picker.FileTypeFilter.Add(".json");
                path = (await picker.PickSingleFileAsync())?.Path;
            }
            if (path is null) return;
            try
            {
                if (new FileInfo(path).Length > 256 * 1024) throw new InvalidDataException("Choose a desktop settings export smaller than 256 KB.");
                // MacDesktopSettingsImportView: validate, then review every value before applying.
                var snapshot = Models.DesktopSettingsImport.Read(await File.ReadAllBytesAsync(path));
                importResult.Text = string.Empty;
                if (await ReviewImportAsync(import.XamlRoot, Path.GetFileName(path), snapshot) is { } text)
                {
                    importResult.Text = text;
                    // A theme change rebuilt the page while applying: show the result on the new one.
                    if (!ReferenceEquals(_open?._scroller.Content, panel)) Refresh();
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException or Zerus.Core.NoteOperationException or Zerus.Core.EditException)
            {
                importResult.Text = error.Message;
            }
        };
        Row(panel, "Desktop settings", "Apply an export from the Zerus desktop (Tauri) app: date format, writing width, appearance, colours, and for the open vault its new-note folder, folder order and kept-open folders.", import);
        panel.Children.Add(importResult);
        Header(panel, "Storage");
        Row(panel, "Notes", null, Caption("Markdown files in your vault"));
        Row(panel, "Preferences", null, Caption(@"%LOCALAPPDATA%\Zerus\WinUI on this PC"));
        Header(panel, "About");
        Row(panel, "Version", "Native Windows preview build", Caption(typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.0.1"));
    }

    private static string Day(string format) =>
        format.Replace("YYYY", "2026", StringComparison.Ordinal).Replace("MM", "12", StringComparison.Ordinal).Replace("DD", "31", StringComparison.Ordinal);

    private static void BuildAppearance(StackPanel panel)
    {
        Header(panel, "Display");
        Row(panel, "Appearance", null, Segmented([("system", "System"), ("light", "Light"), ("dark", "Dark")], Settings.Appearance, value => Settings.Appearance = value));
        BuildInterfaceScale(panel);
        Header(panel, "Colours");
        panel.Children.Add(Caption("Separate light and dark palettes. Pick a preset, or keep the Windows colours."));
        Row(panel, "Light palette", null, PaletteChoice(dark: false));
        Row(panel, "Dark palette", null, PaletteChoice(dark: true));
        BuildColourEditor(panel);
        BuildSidebarItems(panel);
    }

    /// <summary>MacSettingsView "Sidebar": which shortcuts appear above the folders (All notes always does).</summary>
    private static void BuildSidebarItems(StackPanel panel)
    {
        Header(panel, "Sidebar");
        panel.Children.Add(Caption("Hidden items stay available through their shortcuts, links and tabs."));
        var hidden = Sidebar.SidebarItems.Hidden(Settings.HiddenSidebarItems);
        foreach (var (name, _) in Sidebar.SidebarItems.Hideable)
        {
            var toggle = new ToggleSwitch { IsOn = !hidden.Contains(name), OnContent = string.Empty, OffContent = string.Empty, MinWidth = 0 };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, "Show " + name + " in the sidebar");
            toggle.Toggled += (_, _) => Sidebar.SidebarItems.Set(name, toggle.IsOn);
            Row(panel, name, null, toggle);
        }
    }

    private static ComboBox PaletteChoice(bool dark)
    {
        var options = new List<(string, string)> { ("", "Windows default") };
        options.AddRange(ThemePresets.All.Select(preset => (preset.Name, preset.Name)));
        var current = ThemePresets.Name(dark ? Settings.DarkPalette : Settings.LightPalette) ?? ((dark ? Settings.DarkPalette : Settings.LightPalette) is null ? "" : "Custom");
        if (current == "Custom")
        {
            options.Add(("Custom", "Custom"));
        }
        return Choice(options, current, value =>
        {
            var palette = value.Length == 0 ? null : ThemePresets.All.FirstOrDefault(preset => preset.Name == value).Palette;
            if (value == "Custom")
            {
                return;
            }
            if (dark)
            {
                Settings.DarkPalette = palette is null ? null : new(palette);
            }
            else
            {
                Settings.LightPalette = palette is null ? null : new(palette);
            }
        });
    }

    private static void BuildEditor(StackPanel panel)
    {
        Header(panel, "Typography");
        BuildSpacingPreset(panel);
        Row(panel, "Font", null, Segmented([("system", "System"), ("serif", "Serif"), ("rounded", "Rounded")], Settings.NoteFont, value => Settings.NoteFont = value));
        Row(panel, "Line height", null, Choice(AppSettings.LineHeights.Select(value => (Key(value), value.ToString("0.0", CultureInfo.CurrentCulture) + "×")), Key(Nearest(Settings.LineHeight, AppSettings.LineHeights)),
            value => Settings.LineHeight = double.Parse(value, CultureInfo.InvariantCulture)));
        Row(panel, "Paragraph spacing", "Space after each paragraph, relative to the text size.",
            Choice(AppSettings.ParagraphSpacings.Select(value => (Key(value), value == 0 ? "None" : value.ToString("0.##", CultureInfo.CurrentCulture) + " em")), Key(Nearest(Settings.ParagraphSpacing, AppSettings.ParagraphSpacings)),
                value => Settings.ParagraphSpacing = double.Parse(value, CultureInfo.InvariantCulture)));
        BuildAdvancedTypography(panel);
        Header(panel, "Layout");
        Row(panel, "Note size", "Resize note text and images independently of the interface. Saved formatting stays unchanged.",
            Choice(AppSettings.TextSizes.Select(size => (size.ToString(CultureInfo.InvariantCulture), size + "%")), Settings.NoteTextSize.ToString(CultureInfo.InvariantCulture),
                value => Settings.NoteTextSize = int.Parse(value, CultureInfo.InvariantCulture)));
        Row(panel, "Writing width", null, Segmented(AppSettings.NoteWidths.Order().Select(width => (width.ToString(CultureInfo.InvariantCulture), width == 100 ? "Full" : width + "%")).ToArray(),
            Settings.NoteWidth.ToString(CultureInfo.InvariantCulture), value => Settings.NoteWidth = int.Parse(value, CultureInfo.InvariantCulture)));
        Row(panel, "Column alignment", "Applies when the writing column is narrower than the window.",
            Segmented([("left", "Left"), ("center", "Center")], Settings.NoteAlignment == "left" ? "left" : "center", value => Settings.NoteAlignment = value));
        Header(panel, "Writing");
        var links = new ToggleSwitch { IsOn = Settings.NoteLinkShortcuts, OnContent = string.Empty, OffContent = string.Empty, MinWidth = 0 };
        links.Toggled += (_, _) =>
        {
            Settings.NoteLinkShortcuts = links.IsOn;
            Settings.Apply();
        };
        Row(panel, "Note link shortcuts", "Type @ or [[ to find and link a note while writing.", links);
        var code = new ToggleSwitch { IsOn = Settings.CodeBlocks, OnContent = string.Empty, OffContent = string.Empty, MinWidth = 0 };
        code.Toggled += (_, _) =>
        {
            Settings.CodeBlocks = code.IsOn;
            Settings.Apply();
        };
        Row(panel, "Code blocks", "Add code blocks from the toolbar or by typing ``` and Enter. Existing code blocks stay editable when this is off.", code);
    }

    /// <summary>The open vault (root and folders), supplied by the main window.</summary>
    public static Func<(string Root, IReadOnlyList<string> Folders)?>? Vault { get; set; }

    private static void BuildNewNotes(StackPanel panel)
    {
        Header(panel, "New notes");
        if (Vault?.Invoke() is not { } vault)
        {
            panel.Children.Add(Caption("Open a vault to choose where its new notes go."));
            return;
        }
        var stored = Zerus.Core.NoteOperations.StoredDefaultNoteFolder(vault.Root);
        var options = new List<(string, string)> { ("", $"Automatic ({Zerus.Core.NoteOperations.DefaultNoteFolder(vault.Root)})") };
        options.AddRange(vault.Folders.Select(folder => (folder, folder)));
        if (stored is not null && !vault.Folders.Contains(stored))
        {
            options.Add((stored, stored + " (new folder)"));
        }
        var box = new ComboBox { MinWidth = 240 };
        foreach (var (value, label) in options)
        {
            box.Items.Add(new ComboBoxItem { Content = label, Tag = value });
        }
        box.SelectedIndex = Math.Max(0, options.FindIndex(option => option.Item1 == (stored ?? "")));
        // The vault this page reads and writes; a write never goes to another one.
        panel.Children.Add(Caption("For the vault at " + vault.Root));
        var issue = Caption(_newNotesNotice ?? string.Empty);
        _newNotesNotice = null;
        var selecting = false;
        // The stored choice: a refused or failed write shows it again, so the
        // box never claims a folder that wasn't saved.
        var saved = box.SelectedItem;
        void ShowSaved()
        {
            selecting = true;
            box.SelectedItem = saved;
            selecting = false;
        }
        box.SelectionChanged += (_, _) =>
        {
            if (selecting || box.SelectedItem is not ComboBoxItem { Tag: string value }) return;
            if (DefaultFolderBlocked(vault.Root) is { } blocked)
            {
                issue.Text = blocked;
                ShowSaved();
                return;
            }
            try
            {
                Zerus.Core.NoteOperations.SetDefaultNoteFolder(vault.Root, value.Length == 0 ? null : value);
                saved = box.SelectedItem;
                issue.Text = "Saved in this vault (.zerus/note-defaults.json), shared with your other devices.";
            }
            catch (Exception error) when (error is Zerus.Core.NoteOperationException or IOException or UnauthorizedAccessException or Zerus.Core.EditException)
            {
                issue.Text = error.Message;
                ShowSaved();
            }
        };
        Row(panel, "Default folder", "Where New Note puts notes when no folder is selected. Automatic uses an Inbox folder if there is one, else Notes.", box);

        // MacNewNoteSettingsView: type a folder that may not exist yet.
        var typed = new TextBox { PlaceholderText = "Folder name, such as Notes or Work/Projects", MinWidth = 260 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(typed, "New folder");
        var use = new Button { Content = "Use Folder", IsEnabled = false };
        typed.TextChanged += (_, _) => use.IsEnabled = typed.Text.Trim().Length > 0;
        void UseTyped()
        {
            if (DefaultFolderBlocked(vault.Root) is { } blocked)
            {
                issue.Text = blocked;
                return;
            }
            try
            {
                var folder = Zerus.Core.NoteOperations.CleanDefaultFolder(typed.Text);
                Zerus.Core.NoteOperations.SetDefaultNoteFolder(vault.Root, folder);
                var existing = box.Items.OfType<ComboBoxItem>().FirstOrDefault(item => item.Tag as string == folder);
                if (existing is null)
                {
                    existing = new ComboBoxItem { Content = folder + " (new folder)", Tag = folder };
                    box.Items.Add(existing);
                }
                saved = existing;
                ShowSaved();
                typed.Text = string.Empty;
                issue.Text = "Saved in this vault (.zerus/note-defaults.json), shared with your other devices.";
            }
            catch (Exception error) when (error is Zerus.Core.NoteOperationException or IOException or UnauthorizedAccessException or Zerus.Core.EditException)
            {
                issue.Text = error.Message;
            }
        }
        use.Click += (_, _) => UseTyped();
        typed.KeyDown += (_, args) =>
        {
            if (args.Key != Windows.System.VirtualKey.Enter || typed.Text.Trim().Length == 0) return;
            args.Handled = true;
            UseTyped();
        };
        var custom = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        custom.Children.Add(typed);
        custom.Children.Add(use);
        Row(panel, "New folder", "Saved in this vault and shared by all your devices. A folder that does not exist yet is created when a note is first saved there. When you are browsing a folder, new notes stay in that folder. Explicit destinations such as Create linked note take precedence.", custom);
        panel.Children.Add(issue);
    }

    /// <summary>Shown once on the rebuilt New notes page.</summary>
    private static string? _newNotesNotice;

    /// <summary>Why the default folder can't be written to <paramref name="root"/>
    /// now, or null. The page was built for <paramref name="root"/>: if the open
    /// vault changed since (another window, or this one opened another vault),
    /// nothing is written and the page is rebuilt for the vault now open; while
    /// a window on <paramref name="root"/> is opening another vault, writing waits.</summary>
    private static string? DefaultFolderBlocked(string root)
    {
        var current = Vault?.Invoke();
        if (current is not { } open || !string.Equals(open.Root, root, StringComparison.OrdinalIgnoreCase))
        {
            var notice = "The open vault changed while this page was open, so nothing was saved for " + root + "."
                + (current is { } now ? " This page now shows " + now.Root + "; choose its folder again." : " Open a vault to choose where its new notes go.");
            _newNotesNotice = notice;
            _open?.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
            {
                if (_currentPage == "New notes") _open?.Show("New notes");
            });
            return notice;
        }
        return MainWindow.IsVaultBusy(root)
            ? "This vault's window is opening another vault or finishing an operation. Nothing was saved; wait until it has finished, then choose again."
            : null;
    }

    /// <summary>MacCLISettingsView's button titles: Install…, Update… (different bytes) or Reinstall… (same bytes).</summary>
    private static string CliButton(Models.CliInstallState state, string? noun)
    {
        var verb = state switch { Models.CliInstallState.Matches => "Reinstall", Models.CliInstallState.Differs => "Update", _ => "Install" };
        return noun is null ? verb + "…" : verb + " " + noun + "…";
    }

    /// <summary>The install review (MacCLIInstallReview): the destination, and
    /// whether it creates the file or replaces an existing one.</summary>
    private static async Task<bool> ReviewInstallAsync(XamlRoot root, string label, string destination, bool replaces, string? note)
    {
        var text = destination + (replaces ? "\nReplaces the existing file. Any custom changes to that file will be replaced." : "\nCreates this file on this PC.")
            + (note is null ? string.Empty : "\n" + note);
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "Install " + label + "?",
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
            PrimaryButtonText = replaces ? "Replace existing file" : "Install",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        try
        {
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }

    private static void BuildCli(StackPanel panel)
    {
        // MacCLISettingsView: Refresh re-reads what is installed.
        var refresh = new Button { Content = "Refresh" };
        refresh.Click += (_, _) => _open?.Show("CLI & agents");
        Row(panel, "CLI and agent skills", "Use Zerus from a terminal or give an AI agent the same vault commands. Installation stays on this PC.", refresh);
        Header(panel, "Zerus CLI");
        if (Models.CliSetup.BundledVersion is { } version)
        {
            panel.Children.Add(new TextBlock { Text = "Bundled CLI " + version, IsTextSelectionEnabled = true });
        }
        var status = Caption(Models.CliSetup.ExecutableStatus());
        var install = new Button { Content = CliButton(Models.CliSetup.ExecutableState(), "CLI"), IsEnabled = Models.CliSetup.ExecutableBundled };
        install.Click += async (_, _) =>
        {
            var existing = Models.CliSetup.ExecutableState() != Models.CliInstallState.Missing;
            if (!await ReviewInstallAsync(install.XamlRoot, "Zerus CLI", Models.CliSetup.ExecutablePath, existing, "Adds its folder to your user PATH if needed.")) return;
            try
            {
                Models.CliSetup.InstallExecutable();
                status.Text = "Zerus CLI installed at " + Models.CliSetup.ExecutablePath + " · open a new terminal to use `zerus`.";
                install.Content = CliButton(Models.CliSetup.ExecutableState(), "CLI");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                status.Text = error.Message;
            }
        };
        Row(panel, "Command-line tool", @"Installs zerus.exe to %LOCALAPPDATA%\Programs\Zerus\bin and adds it to your PATH.", install);
        panel.Children.Add(status);

        Header(panel, "Agent skills");
        panel.Children.Add(Caption(Models.CliSetup.SkillVersion() is { } skillVersion
            ? "Skill version " + skillVersion + " teaches agents the CLI’s read, review and revision checks."
            : "Teach coding agents to use your vault safely through the CLI."));
        foreach (var agent in Models.CliSetup.Agents)
        {
            var state = Caption(Models.CliSetup.SkillStatus(agent));
            var button = new Button { Content = CliButton(Models.CliSetup.SkillState(agent), null) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Install " + agent.Label + " skill");
            button.Click += async (_, _) =>
            {
                var path = Models.CliSetup.SkillPath(agent);
                if (!await ReviewInstallAsync(button.XamlRoot, agent.Label + " skill", path, File.Exists(path), null)) return;
                try
                {
                    Models.CliSetup.InstallSkill(agent);
                    state.Text = agent.Label + " skill installed at " + path;
                    button.Content = CliButton(Models.CliSetup.SkillState(agent), null);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    state.Text = error.Message;
                }
            };
            var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            controls.Children.Add(state);
            controls.Children.Add(button);
            Row(panel, agent.Label, Models.CliSetup.SkillPath(agent), controls);
        }
        var exported = Caption(string.Empty);
        var export = new Button { Content = "Export skill…" };
        export.Click += async (_, _) =>
        {
            if (export.XamlRoot?.ContentIslandEnvironment?.AppWindowId is not { } window) return;
            var path = await Links.LinkUi.PickSaveFileAsync(window, "zerus-skill", "Markdown", ".md");
            if (path is null) return;
            if (!string.Equals(Path.GetExtension(path), ".md", StringComparison.OrdinalIgnoreCase))
            {
                exported.Text = "Choose a Markdown (.md) file for the skill export.";
                return;
            }
            // MacCLIInstallReview .export: review the destination before writing.
            if (!await ReviewInstallAsync(export.XamlRoot, "Zerus skill export", path, File.Exists(path), null)) return;
            try
            {
                Models.CliSetup.ExportSkill(path);
                exported.Text = "Skill exported to " + path;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                exported.Text = error.Message;
            }
        };
        Row(panel, "Export skill", "Saves the Zerus skill as a Markdown file for another agent.", export);
        panel.Children.Add(exported);

        Header(panel, "This vault");
        if (Vault?.Invoke() is not { } vault)
        {
            panel.Children.Add(Caption("Open a vault to register it for the CLI."));
            return;
        }
        var (registered, isDefault, registeredName) = Models.CliSetup.VaultStatus(vault.Root);
        var name = new TextBox { Text = registeredName ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(vault.Root)), MinWidth = 200 };
        // MacCLISetupView starts "Make this the default CLI vault" off; registering
        // still makes the vault the default when vaults.json has none.
        var makeDefault = new CheckBox { Content = "Default vault", IsChecked = false };
        var result = Caption(registered ? (isDefault ? "Registered as the default vault." : "Registered.") : "Not registered.");
        var register = new Button { Content = registered ? "Update" : "Register" };
        register.Click += async (_, _) =>
        {
            try
            {
                // MacCLISetupView: review what changes before writing vaults.json.
                var review = Models.CliSetup.PrepareRegistration(vault.Root, name.Text, makeDefault.IsChecked == true);
                if (!await ConfirmRegistrationAsync(register.XamlRoot, review.Plan)) return;
                Models.CliSetup.CommitRegistration(review);
                var now = Models.CliSetup.VaultStatus(vault.Root);
                result.Text = "Registered " + review.Plan.Name + (now.Default ? " as the default vault" : string.Empty) + ". Agents can find it with zerus vault list --json.";
                register.Content = "Update";
            }
            catch (Exception error) when (error is Zerus.Core.NoteOperationException or Zerus.Core.RegistryException or Zerus.Core.VaultException or IOException or UnauthorizedAccessException)
            {
                result.Text = error.Message;
            }
        };
        var controls2 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        controls2.Children.Add(name);
        controls2.Children.Add(makeDefault);
        controls2.Children.Add(register);
        Row(panel, "Set up for CLI use", @"Adds this vault to %APPDATA%\zerus\vaults.json (shared with the CLI) and gives it a .zerus/vault.json identity. Registration keeps your notes unchanged.", controls2);
        panel.Children.Add(result);
        BuildCliMetadata(panel, vault.Root);
    }

    /// <summary>MacCLISetupView's "Register this vault?" confirmation.</summary>
    private static async Task<bool> ConfirmRegistrationAsync(XamlRoot root, Zerus.Core.VaultRegistrationPlan plan)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = WindowDark ? ElementTheme.Dark : ElementTheme.Light,
            Title = "Register this vault?",
            Content = new TextBlock { Text = plan.Summary(), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
            PrimaryButtonText = "Register reviewed vault",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        try
        {
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }

    private static string Key(double value) => value.ToString(CultureInfo.InvariantCulture);

    private static double Nearest(double value, double[] options) => options.MinBy(option => Math.Abs(option - value));

    // ---- Controls ----

    private static void Header(StackPanel panel, string text) => panel.Children.Add(new TextBlock
    {
        Text = text,
        Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
        Margin = new Thickness(0, panel.Children.Count == 0 ? 0 : 18, 0, 4),
    });

    private static TextBlock Caption(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static void Row(StackPanel panel, string label, string? help, FrameworkElement control)
    {
        var grid = new Grid
        {
            Padding = new Thickness(16, 12, 16, 12),
            ColumnSpacing = 16,
            CornerRadius = new CornerRadius(6),
            Background = ThemeBrush("CardBackgroundFillColorDefaultBrush"),
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 180 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["BodyTextBlockStyle"] });
        if (help is not null)
        {
            text.Children.Add(Caption(help));
        }
        grid.Children.Add(text);
        Grid.SetColumn(control, 1);
        control.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(control);
        panel.Children.Add(grid);
    }

    private static ComboBox Choice(IEnumerable<(string Value, string Label)> options, string current, Action<string> set)
    {
        var list = options.ToList();
        var box = new ComboBox { MinWidth = 200 };
        foreach (var (value, label) in list)
        {
            box.Items.Add(new ComboBoxItem { Content = label, Tag = value });
        }
        box.SelectedIndex = Math.Max(0, list.FindIndex(option => option.Value == current));
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem is ComboBoxItem { Tag: string value })
            {
                set(value);
                Settings.Apply();
            }
        };
        return box;
    }

    private static RadioButtons Segmented((string Value, string Label)[] options, string current, Action<string> set)
    {
        var group = new RadioButtons { MaxColumns = options.Length };
        foreach (var (value, label) in options)
        {
            group.Items.Add(new RadioButton { Content = label, Tag = value, MinWidth = 0 });
        }
        group.SelectedIndex = Math.Max(0, Array.FindIndex(options, option => option.Value == current));
        // RadioButtons shows its selection only once loaded; check the button too.
        if (group.Items[group.SelectedIndex] is RadioButton selected) selected.IsChecked = true;
        // Loading re-raises the initial selection; only a new choice applies.
        var chosen = options[group.SelectedIndex].Value;
        group.SelectionChanged += (_, _) =>
        {
            if (group.SelectedItem is RadioButton { Tag: string value } && value != chosen)
            {
                chosen = value;
                set(value);
                Settings.Apply();
            }
        };
        return group;
    }
}
