using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Zerus.App;

/// <summary>
/// Export → PDF (NativePDFExport): renders the note's print HTML in a hidden
/// WebView2 and writes the PDF straight to the chosen file, without the print
/// window. Scripts are off and only the generated page may load (its images
/// are embedded).
/// </summary>
public sealed partial class MainWindow
{
    private async Task WritePdfAsync(string html, string target)
    {
        // A temporary page: NavigateToString is limited to 2 MB, and notes with
        // images embed them in the HTML.
        var folder = Path.Combine(Path.GetTempPath(), "Zerus", "PDF export", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var page = Path.Combine(folder, "note.html");
        await File.WriteAllTextAsync(page, html, new System.Text.UTF8Encoding(false));
        var address = new Uri(page).AbsoluteUri;
        var view = new WebView2
        {
            Width = 16,
            Height = 16,
            Opacity = 0,
            IsHitTestVisible = false,
            IsTabStop = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(view, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        Grid.SetColumnSpan(view, 4);
        Grid.SetRowSpan(view, 2);
        Workspace.Children.Add(view);
        try
        {
            await view.EnsureCoreWebView2Async();
            var core = view.CoreWebView2;
            core.Settings.IsScriptEnabled = false;
            core.NavigationStarting += (_, args) =>
            {
                if (args.Uri != address && !args.Uri.StartsWith("data:", StringComparison.Ordinal)) args.Cancel = true;
            };
            var loaded = new TaskCompletionSource<bool>();
            core.NavigationCompleted += (_, args) => loaded.TrySetResult(args.IsSuccess);
            core.Navigate(address);
            if (!await loaded.Task)
            {
                throw new IOException("The note couldn't be prepared for PDF export.");
            }
            if (!await core.PrintToPdfAsync(target, null))
            {
                throw new IOException("The PDF couldn't be written to " + target + ".");
            }
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            throw new IOException("PDF export needs the Microsoft Edge WebView2 Runtime: " + error.Message, error);
        }
        finally
        {
            Workspace.Children.Remove(view);
            view.Close();
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                App.Log(error);
            }
        }
    }
}
