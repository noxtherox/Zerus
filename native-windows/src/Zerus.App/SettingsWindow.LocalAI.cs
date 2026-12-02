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

        Header(panel, "Requirements");
        panel.Children.Add(Caption("A Copilot+ PC (the model runs on its NPU), or a PC with a supported graphics card and the latest driver from its maker. The language model isn't offered in China."));
        if (state == OnDeviceAIState.NotRegistered)
        {
            panel.Children.Add(Caption("Windows offers its language model only to apps registered with Windows (package identity with the systemAIModels capability). This copy of Zerus runs unregistered, so its sparse package must be registered first; see native-windows/packaging/sparse."));
        }
        Header(panel, "Ask Your Notes");
        panel.Children.Add(Caption("Finds the most relevant notes with keyword search, then answers only from them and quotes the passages it used. Changes are always shown for review before they are saved."));
    }
}
