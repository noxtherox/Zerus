using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.LocalAI;

namespace Zerus.App;

/// <summary>
/// The On-device AI settings page (macOS MacLocalAISettingsPane). The Mac
/// downloads MLX models; Windows uses the system language model, so this
/// page shows whether it can run here, offers the model download through
/// Windows Update when the PC supports it, and explains what is missing.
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
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        if (state == OnDeviceAIState.NotInstalled)
        {
            var download = new Button { Content = "Download Model…", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            download.Click += async (_, _) =>
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = download.XamlRoot,
                    Title = "Download the language model?",
                    Content = new TextBlock
                    {
                        Text = "An optional Windows language model will be downloaded (several GB of storage). The download runs in the background through Windows Update; you can follow it in Settings › Windows Update and remove the model later in Settings › System › AI components.",
                        TextWrapping = TextWrapping.Wrap,
                    },
                    PrimaryButtonText = "Download",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close,
                };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
                download.IsEnabled = false;
                status.Text = "Downloading the language model through Windows Update…";
                var issue = await OnDeviceAI.InstallAsync();
                status.Text = issue ?? "Ready: Ask Your Notes (Ctrl+J), summaries and edits are available.";
                download.IsEnabled = issue is not null;
            };
            actions.Children.Add(download);
        }
        var refresh = new Button { Content = "Check Again" };
        refresh.Click += (_, _) => Show("On-device AI");
        actions.Children.Add(refresh);
        panel.Children.Add(actions);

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
