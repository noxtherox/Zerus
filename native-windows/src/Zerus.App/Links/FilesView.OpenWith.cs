using Microsoft.UI.Xaml.Controls;

namespace Zerus.App.Links;

/// <summary>"Open in &lt;default app&gt;" and the Open With submenu
/// (macOS <c>MacFileHubPane.fileMenu</c>), filled when the menu opens.</summary>
internal sealed partial class FilesView
{
    private static string OpenLabel(string path)
    {
        try
        {
            return OpenWith.DefaultAppName(path) is { } app ? "Open in " + app : "Open";
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or DllNotFoundException or EntryPointNotFoundException)
        {
            return "Open";
        }
    }

    private void AddOpenWith(MenuFlyout menu, string path)
    {
        var apps = new MenuFlyoutSubItem { Text = "Open With", Icon = new FontIcon { Glyph = "" } };
        menu.Items.Add(apps);
        menu.Opening += (_, _) =>
        {
            apps.Items.Clear();
            List<OpenWith.Handler> handlers;
            try
            {
                handlers = OpenWith.Handlers(path);
            }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException or DllNotFoundException or EntryPointNotFoundException)
            {
                App.Log(error);
                handlers = [];
            }
            foreach (var handler in handlers)
            {
                apps.Items.Add(LinkUi.MenuItem(handler.Name, string.Empty, () =>
                {
                    _issue.Text = OpenWith.Open(path, handler.Id) ? string.Empty : $"{handler.Name} couldn't open this document.";
                }));
            }
            if (handlers.Count > 0) apps.Items.Add(new MenuFlyoutSeparator());
            apps.Items.Add(LinkUi.MenuItem("Choose another app…", string.Empty, () =>
            {
                if (App.Automation) return; // The system chooser is modal; UI tests stop at the list.
                OpenWith.ChooseOther(Microsoft.UI.Win32Interop.GetWindowFromWindowId(_window), path);
            }));
        };
    }
}
