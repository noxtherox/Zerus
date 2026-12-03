using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.LocalAI;

namespace Zerus.App;

/// <summary>
/// The On-device AI settings page (macOS MacLocalAISettingsPane). The Mac
/// downloads MLX models; Windows uses the system language model, so this
/// page lists the model, offers its download through Windows Update (with
/// progress and Cancel Download) when the PC supports it, deletes the search
/// indexes, and explains what Windows manages itself (removing the model, the
/// metered-network rule) and what is missing.
/// </summary>
internal sealed partial class SettingsWindow
{
    private NavigationView? _navigation;

    /// <summary>Opens Settings on <paramref name="page"/>.</summary>
    public static void ShowPage(string page)
    {
        ShowSingle();
        if (_open?._navigation is { } navigation
            && navigation.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(item => item.Tag as string == page) is { } item)
        {
            navigation.SelectedItem = item;
        }
    }

    private void BuildOnDeviceAI(StackPanel panel)
    {
        Header(panel, "On-device AI");
        panel.Children.Add(Caption("Ask questions about your notes, summarize and edit with the Windows language model, which runs entirely on this PC. Notes and questions never leave it."));
        var (state, limitation) = OnDeviceAI.Check();
        var status = new TextBlock
        {
            Text = state == OnDeviceAIState.Ready ? "Ready: Ask Your Notes (Ctrl+J), summaries and edits are available." : limitation,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(status, "On-device AI status");
        panel.Children.Add(status);
        BuildLocalAIModels(panel, state, status);

        if (state == OnDeviceAIState.Ready && Vault?.Invoke() is { Root: var root })
        {
            BuildLocalAIIndex(panel, root);
        }

        Header(panel, "Requirements");
        panel.Children.Add(Caption("A Copilot+ PC (the model runs on its NPU), or a PC with a supported graphics card and the latest driver from its maker. The language model isn't offered in China."));
        if (state == OnDeviceAIState.NotRegistered)
        {
            panel.Children.Add(Caption("Windows offers its language model only to apps registered with Windows (package identity with the systemAIModels capability). This copy of Zerus runs unregistered, so its sparse package must be registered first; see native-windows/packaging/sparse."));
        }
        Header(panel, "Ask Your Notes");
        panel.Children.Add(Caption("Finds the most relevant notes with the vault's search index (keyword ranking until it is built), then answers only from them and quotes the passages it used. Changes are always shown for review before they are saved."));
    }

    /// <summary>macOS "Models" section: the Windows language model and its
    /// embeddings with their state, Download Model… / Cancel Download with
    /// progress, Delete Search Indexes…, and the Windows equivalents of the
    /// Mac's model removal and "Download on any network".</summary>
    private void BuildLocalAIModels(StackPanel panel, OnDeviceAIState state, TextBlock status)
    {
        Header(panel, "Models");
        var models = new (string Name, string Detail)[]
        {
            ("Windows language model (Phi Silica)", "Ask, summaries and edits · several GB · managed by Windows"),
            ("Windows text embeddings", "Semantic search · included with the language model"),
        };
        var states = new List<(TextBlock Text, ProgressBar Bar)>();
        foreach (var (name, detail) in models)
        {
            var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(text, name + " state");
            var bar = new ProgressBar { Width = 140, Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(bar, name + " download progress");
            var cell = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            cell.Children.Add(bar);
            cell.Children.Add(text);
            Row(panel, name, detail, cell);
            states.Add((text, bar));
        }
        var download = new Button { Content = "Download Model…", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        var cancel = new Button { Content = "Cancel Download" };
        var delete = new Button { Content = "Delete Search Indexes…" };
        var refresh = new Button { Content = "Check Again" };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        actions.Children.Add(download);
        actions.Children.Add(cancel);
        actions.Children.Add(delete);
        actions.Children.Add(refresh);
        panel.Children.Add(actions);
        var issue = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Firebrick), Visibility = Visibility.Collapsed };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(issue, "ModelDownloadIssue");
        panel.Children.Add(issue);
        string? deleteIssue = null;

        void Render()
        {
            var current = OnDeviceAI.Downloading ? state : OnDeviceAI.Check().State;
            foreach (var (text, bar) in states)
            {
                text.Text = OnDeviceAI.Downloading
                    ? OnDeviceAI.DownloadProgress is { } fraction ? "Downloading " + fraction.ToString("P0", System.Globalization.CultureInfo.CurrentCulture) : "Downloading…"
                    : current switch
                    {
                        OnDeviceAIState.Ready => "Installed",
                        OnDeviceAIState.NotInstalled => "Not downloaded",
                        _ => "Unavailable",
                    };
                bar.Visibility = OnDeviceAI.Downloading ? Visibility.Visible : Visibility.Collapsed;
                bar.IsIndeterminate = OnDeviceAI.DownloadProgress is null;
                bar.Value = OnDeviceAI.DownloadProgress ?? 0;
            }
            download.Visibility = !OnDeviceAI.Downloading && current == OnDeviceAIState.NotInstalled ? Visibility.Visible : Visibility.Collapsed;
            cancel.Visibility = OnDeviceAI.Downloading ? Visibility.Visible : Visibility.Collapsed;
            delete.Visibility = current == OnDeviceAIState.Ready || LocalAIIndexing.HasStoredIndexes() ? Visibility.Visible : Visibility.Collapsed;
            delete.IsEnabled = !OnDeviceAI.Downloading;
            var message = deleteIssue ?? OnDeviceAI.DownloadIssue;
            issue.Text = message ?? string.Empty;
            issue.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
            if (!OnDeviceAI.Downloading && current != state)
            {
                Show("On-device AI");
                return;
            }
            status.Text = OnDeviceAI.Downloading ? "Downloading the language model through Windows Update…"
                : current == OnDeviceAIState.Ready ? "Ready: Ask Your Notes (Ctrl+J), summaries and edits are available." : OnDeviceAI.Limitation(current);
        }

        void OnDownload() => Render();
        OnDeviceAI.DownloadChanged += OnDownload;
        actions.Unloaded += (_, _) => OnDeviceAI.DownloadChanged -= OnDownload;
        download.Click += async (_, _) =>
        {
            var dialog = new ContentDialog
            {
                XamlRoot = download.XamlRoot,
                Title = "Download the language model?",
                Content = new TextBlock
                {
                    Text = "An optional Windows language model will be downloaded (several GB of storage). The download runs in the background through Windows Update; you can follow it here or in Settings › Windows Update, and remove the model later in Settings › System › AI components.",
                    TextWrapping = TextWrapping.Wrap,
                },
                PrimaryButtonText = "Download",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            deleteIssue = null;
            await OnDeviceAI.InstallAsync();
        };
        cancel.Click += (_, _) => OnDeviceAI.CancelDownload();
        delete.Click += async (_, _) =>
        {
            var dialog = new ContentDialog
            {
                XamlRoot = delete.XamlRoot,
                Title = "Delete the on-device search indexes?",
                Content = new TextBlock
                {
                    Text = "Your notes are not affected. Each vault's index is built again when its notes change or with Rebuild Index. Windows manages the language model itself: remove it in Settings › System › AI components.",
                    TextWrapping = TextWrapping.Wrap,
                },
                PrimaryButtonText = "Delete",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            deleteIssue = await LocalAIIndexing.DeleteAllAsync();
            Render();
        };
        refresh.Click += (_, _) => Show("On-device AI");
        Render();

        Row(panel, "Download on any network", "Windows Update decides this for the model: over a metered connection it downloads only when \u201cDownload updates over metered connections\u201d is on in Windows Update › Advanced options.",
            new HyperlinkButton { Content = "Windows Update options", NavigateUri = new Uri("ms-settings:windowsupdate-options") });
    }

    /// <summary>macOS "This vault" section: the semantic index's progress and Rebuild Index.</summary>
    private void BuildLocalAIIndex(StackPanel panel, string root)
    {
        Header(panel, "This vault");
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(status, "SearchIndexStatus");
        var ring = new ProgressRing { IsActive = false, Width = 16, Height = 16, Visibility = Visibility.Collapsed };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        line.Children.Add(ring);
        line.Children.Add(status);
        var issue = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Firebrick), Visibility = Visibility.Collapsed };
        var rebuild = new Button { Content = "Rebuild Index" };
        void Render()
        {
            var progress = LocalAIIndexing.Progress(root);
            status.Text = progress.Running || progress.Total > 0
                ? progress.Indexed.ToString(System.Globalization.CultureInfo.CurrentCulture) + " of " + progress.Total.ToString(System.Globalization.CultureInfo.CurrentCulture) + " notes"
                : "Not built yet";
            ring.IsActive = progress.Running;
            ring.Visibility = progress.Running ? Visibility.Visible : Visibility.Collapsed;
            issue.Text = progress.Issue ?? string.Empty;
            issue.Visibility = progress.Issue is null ? Visibility.Collapsed : Visibility.Visible;
            rebuild.IsEnabled = !progress.Running;
        }
        void OnChanged(string changed)
        {
            if (string.Equals(changed, root, StringComparison.OrdinalIgnoreCase)) DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, Render);
        }
        LocalAIIndexing.Changed += OnChanged;
        status.Unloaded += (_, _) => LocalAIIndexing.Changed -= OnChanged;
        rebuild.Click += (_, _) =>
        {
            rebuild.IsEnabled = false;
            Links.LinkUi.Fire(LocalAIIndexing.RebuildAsync(root));
        };
        Render();
        Row(panel, "Search index", "Lets Ask Your Notes find notes by meaning, not just keywords.", line);
        panel.Children.Add(issue);
        panel.Children.Add(rebuild);
        panel.Children.Add(Caption("The index is stored only on this PC and is never synced. Keyword search works while it builds."));
    }
}
