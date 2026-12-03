using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Models;

namespace Zerus.App;

/// <summary>
/// Print and PDF export (macOS Print… / Export → PDF): shows the note's
/// print HTML (NoteExport.PrintHtml) in WebView2 with the Mac's warnings,
/// then prints through the system dialog or saves a PDF.
/// </summary>
internal sealed partial class PrintWindow : Window
{
    private readonly WebView2 _view = new();
    private readonly string _html;
    private readonly string _suggestedName;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.8 };

    public PrintWindow(string title, string html, IReadOnlyList<string> warnings, string suggestedName)
    {
        _html = html;
        _suggestedName = suggestedName;
        Title = "Print – " + title;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Zerus.ico"));
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(900 * scale), (int)(860 * scale)));

        var print = new Button { Content = "Print…", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        print.Click += (_, _) => _view.CoreWebView2?.ShowPrintUI(Microsoft.Web.WebView2.Core.CoreWebView2PrintDialogKind.Browser);
        var pdf = new Button { Content = "Save as PDF…" };
        pdf.Click += async (_, _) => await SavePdfAsync();
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Thickness(12) };
        bar.Children.Add(print);
        bar.Children.Add(pdf);
        _status.Text = warnings.Count == 0 ? string.Empty : "Before printing: " + string.Join(" ", warnings);
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(bar);
        var statusHost = new Border { Child = _status, Padding = new Thickness(12, 0, 12, 8) };
        Grid.SetRow(statusHost, 1);
        layout.Children.Add(statusHost);
        Grid.SetRow(_view, 2);
        layout.Children.Add(_view);
        layout.RequestedTheme = AppSettings.Current.Appearance switch { "light" => ElementTheme.Light, "dark" => ElementTheme.Dark, _ => ElementTheme.Default };
        Content = layout;
        InterfaceScale.Track(this);
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            await _view.EnsureCoreWebView2Async();
            // The print HTML embeds its images; scripts and navigation aren't needed.
            _view.CoreWebView2.Settings.IsScriptEnabled = false;
            _view.CoreWebView2.NavigationStarting += (_, args) =>
            {
                if (!args.Uri.StartsWith("data:", StringComparison.Ordinal) && args.Uri != "about:blank") args.Cancel = true;
            };
            _view.NavigateToString(_html);
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            _status.Text = "Printing needs the Microsoft Edge WebView2 Runtime: " + error.Message;
        }
    }

    private async Task SavePdfAsync()
    {
        if (_view.CoreWebView2 is null) return;
        var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(AppWindow.Id) { SuggestedFileName = _suggestedName };
        picker.FileTypeChoices.Add("PDF", ["." + "pdf"]);
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        var ok = await _view.CoreWebView2.PrintToPdfAsync(file.Path, null);
        _status.Text = ok ? "Saved " + file.Path : "Couldn't save the PDF.";
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
