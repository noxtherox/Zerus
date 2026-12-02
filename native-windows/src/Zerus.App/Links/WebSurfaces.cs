using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Zerus.Core;
using Zerus.Core.Links;

namespace Zerus.App.Links;

/// <summary>
/// WebView2 set-up shared by the live page, HTML preview and PDF reader:
/// one environment with its own data folder, and private (InPrivate)
/// controllers so pages keep no cookies or storage (the Mac uses a
/// non-persistent WKWebsiteDataStore).
/// </summary>
internal static class WebSurface
{
    private static Task<CoreWebView2Environment>? _environment;

    /// <param name="profile">A separate InPrivate profile (HTML previews keep their own download settings).</param>
    public static async Task<CoreWebView2> PrepareAsync(WebView2 view, string? profile = null)
    {
        _environment ??= CoreWebView2Environment.CreateWithOptionsAsync(string.Empty, Path.Combine(LinkUi.DeviceDirectory, "WebView2"), new CoreWebView2EnvironmentOptions()).AsTask();
        var environment = await _environment;
        var options = environment.CreateCoreWebView2ControllerOptions();
        options.IsInPrivateModeEnabled = true;
        if (profile is not null) options.ProfileName = profile;
        await view.EnsureCoreWebView2Async(environment, options);
        var core = view.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = true;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        // Camera, microphone, location, notifications…: always denied.
        core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
        return core;
    }

    public static string Unavailable(Exception error) => "Previews need the Microsoft Edge WebView2 Runtime: " + error.Message;

    public static bool IsWebError(Exception error) => error is System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or IOException;
}

/// <summary>
/// A saved link's live page (<c>MacLivePage</c>): http(s) navigation only,
/// private data, permissions denied, pop-ups opened in the browser. Scripts
/// stay off until the user allows them for this view.
/// </summary>
internal sealed partial class LivePage : UserControl
{
    private readonly WebView2 _view = new();
    private readonly TextBlock _status = LinkUi.Caption("Loading page…");
    private readonly ToggleSwitch _scripts = new() { OnContent = "Scripts on", OffContent = "Scripts off", MinWidth = 0 };
    private readonly string _address;
    private CoreWebView2? _core;

    public LivePage(string address, bool expanded, Action toggleExpanded)
    {
        _address = address;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_scripts, "Allow scripts on this page");
        ToolTipService.SetToolTip(_scripts, "Pages render without JavaScript until you allow it. Data is never kept.");
        _scripts.Toggled += (_, _) =>
        {
            if (_core is null) return;
            _core.Settings.IsScriptEnabled = _scripts.IsOn;
            _core.Reload();
        };
        var bar = new Grid { Padding = new Thickness(8, 4, 8, 4), ColumnSpacing = 8 };
        foreach (var width in new[] { new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto })
        {
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        }
        bar.Children.Add(new TextBlock { Text = "Live page", Style = LinkUi.Style("CaptionTextBlockStyle"), Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center });
        var controls = new UIElement[]
        {
            _scripts,
            LinkUi.Button("Reload", () => _core?.Reload()),
            LinkUi.Button(expanded ? "Show notes" : "Expand page", toggleExpanded),
            LinkUi.Button("Open in browser", () => LinkUi.Fire(LinkUi.OpenInBrowserAsync(_address))),
        };
        for (var index = 0; index < controls.Length; index++)
        {
            Grid.SetColumn((FrameworkElement)controls[index], index + 1);
            bar.Children.Add(controls[index]);
        }
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(bar);
        var status = new Border { Child = _status, Padding = new Thickness(8, 0, 8, 4) };
        Grid.SetRow(status, 1);
        layout.Children.Add(status);
        Grid.SetRow(_view, 2);
        layout.Children.Add(_view);
        Content = layout;
        Loaded += async (_, _) => await LoadAsync();
        Unloaded += (_, _) => _view.Close();
    }

    private async Task LoadAsync()
    {
        if (_core is not null) return;
        if (!Uri.TryCreate(_address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            _status.Text = "This saved link has an invalid web address. Use Edit URL to repair it.";
            return;
        }
        try
        {
            var core = _core = await WebSurface.PrepareAsync(_view);
            core.Settings.IsScriptEnabled = false;
            core.NavigationStarting += (_, args) =>
            {
                var scheme = Uri.TryCreate(args.Uri, UriKind.Absolute, out var target) ? target.Scheme : string.Empty;
                if (scheme is not ("http" or "https")) args.Cancel = true;
                else _status.Text = "Loading page…";
            };
            core.NavigationCompleted += (_, args) =>
            {
                _status.Text = args.IsSuccess || args.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled ? string.Empty
                    : "Page unavailable: " + args.WebErrorStatus + ". Use Open in browser.";
            };
            core.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                LinkUi.Launch(args.Uri);
            };
            core.DownloadStarting += (_, args) => args.Cancel = true;
            core.Navigate(uri.AbsoluteUri);
        }
        catch (Exception error) when (WebSurface.IsWebError(error))
        {
            _status.Text = WebSurface.Unavailable(error);
        }
    }
}

/// <summary>
/// The PDF reader (<c>MacPDFReader</c>): the file in WebView2's PDF viewer,
/// which brings page navigation, zoom, search (Ctrl+F), rotation and
/// printing. A page box jumps to a page. Navigation away from the file is refused.
/// </summary>
internal sealed partial class PdfView : UserControl
{
    private readonly WebView2 _view = new();
    private readonly TextBlock _status = LinkUi.Caption(string.Empty);
    private readonly NumberBox _page = new() { Minimum = 1, Value = 1, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, MinWidth = 110, Header = null };
    private readonly string _path;
    private readonly string _uri;
    private CoreWebView2? _core;

    public PdfView(string path)
    {
        _path = path;
        _uri = new Uri(path).AbsoluteUri;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_page, "Page");
        var go = LinkUi.Button("Go to page", () => Navigate((int)Math.Max(1, double.IsNaN(_page.Value) ? 1 : _page.Value)));
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Thickness(8, 4, 8, 4) };
        bar.Children.Add(_page);
        bar.Children.Add(go);
        bar.Children.Add(new TextBlock { Text = "Zoom, search (Ctrl+F) and printing are in the reader's toolbar.", Style = LinkUi.Style("CaptionTextBlockStyle"), Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center });
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(bar);
        Grid.SetRow(_status, 1);
        layout.Children.Add(_status);
        Grid.SetRow(_view, 2);
        layout.Children.Add(_view);
        Content = layout;
        Loaded += async (_, _) => await LoadAsync();
        Unloaded += (_, _) => _view.Close();
    }

    private void Navigate(int page) => _core?.Navigate(_uri + "#page=" + page.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private async Task LoadAsync()
    {
        if (_core is not null) return;
        try
        {
            var core = _core = await WebSurface.PrepareAsync(_view);
            core.NavigationStarting += (_, args) =>
            {
                var target = args.Uri.Split('#')[0];
                if (!string.Equals(target, _uri, StringComparison.OrdinalIgnoreCase))
                {
                    args.Cancel = true;
                    if (target.StartsWith("http", StringComparison.OrdinalIgnoreCase)) LinkUi.Launch(target);
                }
            };
            core.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                LinkUi.Launch(args.Uri);
            };
            core.NavigationCompleted += (_, args) => _status.Text = args.IsSuccess ? string.Empty : "The PDF couldn't be shown: " + args.WebErrorStatus;
            core.Navigate(_uri);
        }
        catch (Exception error) when (WebSurface.IsWebError(error))
        {
            _status.Text = WebSurface.Unavailable(error);
        }
    }

    public string Path => _path;
}

/// <summary>
/// HTML preview (<c>MacHTMLPreviewView</c>/<c>MacHTMLPreviewSession</c>):
/// the document is reviewed first; documents with scripts or external
/// resources need a choice — Only link, Safe preview (scripts and external
/// loads disabled) or Full preview (scripts in an opaque sandboxed frame,
/// requests limited to the reviewed origins). A Full approval is kept per
/// document on this PC and expires when the file or its origins change.
/// </summary>
internal sealed partial class HtmlPreview : UserControl
{
    private const string PreferencesFile = "html-preview.json";
    private const string Host = "zerus-html-preview.invalid";
    private readonly WebView2 _view = new();
    private readonly TextBlock _label = new() { Style = LinkUi.Style("CaptionTextBlockStyle"), Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _issue = LinkUi.Caption(string.Empty, 1);
    private readonly Border _surface = new();
    private readonly string _path;
    private readonly string _key;
    private HtmlPreviewDocument? _document;
    private HtmlPreviewMode? _mode;
    private bool _approvalExpired;
    private CoreWebView2? _core;
    private string? _page;
    private string? _folder;

    /// <param name="identity">The preference identity (the file hub id or the canonical path).</param>
    public HtmlPreview(string path, string identity)
    {
        _path = path;
        _key = LinkUi.Hash(identity);
        _issue.Foreground = LinkUi.Brush("SystemFillColorCriticalBrush");
        var bar = new Grid { Padding = new Thickness(8, 4, 8, 4), ColumnSpacing = 8 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.Children.Add(_label);
        var choose = LinkUi.Button("Choose HTML preview…", () => LinkUi.Fire(ChooseAsync()));
        Grid.SetColumn(choose, 1);
        bar.Children.Add(choose);
        var reload = LinkUi.Button("Reload", () => LinkUi.Fire(PrepareAsync()));
        Grid.SetColumn(reload, 2);
        bar.Children.Add(reload);
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var downloads = LinkUi.Button("Downloads", HtmlDownloads.Show, "HTML downloads");
        Grid.SetColumn(downloads, 3);
        bar.Children.Add(downloads);
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(bar);
        var issue = new Border { Child = _issue, Padding = new Thickness(8, 0, 8, 4) };
        Grid.SetRow(issue, 1);
        layout.Children.Add(issue);
        Grid.SetRow(_surface, 2);
        layout.Children.Add(_surface);
        Content = layout;
        Loaded += async (_, _) => await PrepareAsync();
        Unloaded += (_, _) =>
        {
            var folder = _folder;
            // Accepted downloads keep their web view alive until they finish (MacHTMLDownloads).
            HtmlDownloads.CloseWhenIdle(_core, () =>
            {
                _view.Close();
                if (folder is not null)
                {
                    try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            });
        };
    }

    /// <summary>The current mode (null until chosen), for tests and the label.</summary>
    public HtmlPreviewMode? Mode => _mode;

    private async Task PrepareAsync()
    {
        _issue.Text = string.Empty;
        HtmlPreviewDocument document;
        var saved = LinkUi.ReadMap(PreferencesFile).GetValueOrDefault(_key);
        try
        {
            document = await Task.Run(() => HtmlPreviewDocument.Load(_path));
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _document = null;
            _mode = saved == "link" ? HtmlPreviewMode.Link : null;
            _issue.Text = error.Message;
            Render();
            return;
        }
        _document = document;
        var prior = saved?.Split('|')[0];
        _approvalExpired = prior == "full" && saved != FullRecord(document);
        _mode = _approvalExpired ? null : prior switch
        {
            "link" => HtmlPreviewMode.Link,
            "safe" => HtmlPreviewMode.Safe,
            "full" => HtmlPreviewMode.Full,
            _ => document.NeedsChoice ? null : HtmlPreviewMode.Safe,
        };
        if (prior is null && _mode == HtmlPreviewMode.Safe) Remember("safe");
        Render();
        if (_mode is null && !App.Automation) await ChooseAsync();
    }

    private static string FullRecord(HtmlPreviewDocument document) => "full|" + document.Fingerprint + "|v1|" + LinkUi.Hash(string.Join(' ', document.Origins));

    private void Remember(string value)
    {
        var map = LinkUi.ReadMap(PreferencesFile);
        map[_key] = value;
        LinkUi.WriteMap(PreferencesFile, map);
    }

    private void Render()
    {
        _label.Text = _mode switch
        {
            HtmlPreviewMode.Safe => "Safe preview · scripts and external resources disabled",
            HtmlPreviewMode.Full => "Full preview · isolated",
            HtmlPreviewMode.Link => "HTML · only linked",
            _ => "Choose how to preview this HTML file",
        };
        if (_document is { } document && _mode is HtmlPreviewMode.Safe or HtmlPreviewMode.Full)
        {
            _surface.Child = _view;
            LinkUi.Fire(ShowAsync(document, _mode.Value));
        }
        else
        {
            _surface.Child = new TextBlock
            {
                Text = _mode == HtmlPreviewMode.Link ? "The HTML file is linked without rendering. Use Open externally to view it." : "Choose a preview mode, or use Open externally.",
                Opacity = 0.7,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(16),
            };
        }
    }

    private static string Quoted(string value) => "'" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal) + "'";

    private async Task ShowAsync(HtmlPreviewDocument document, HtmlPreviewMode mode)
    {
        try
        {
            var html = document.IsolatedHtml(mode);
            if (_core is null)
            {
                _core = await WebSurface.PrepareAsync(_view, "HtmlPreview");
                _folder = Path.Combine(LinkUi.DeviceDirectory, "Preview", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(_folder);
                _core.SetVirtualHostNameToFolderMapping(Host, _folder, CoreWebView2HostResourceAccessKind.Deny);
                _core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
                _core.WebResourceRequested += (_, args) =>
                {
                    if (_document is not { } current || _mode is not { } active || !current.Allows(args.Request.Uri, active, _page))
                    {
                        args.Response = _core.Environment.CreateWebResourceResponse(null, 403, "Blocked", string.Empty);
                    }
                };
                _core.NavigationStarting += (_, args) =>
                {
                    if (args.Uri != _page)
                    {
                        args.Cancel = true;
                        if (args.IsUserInitiated) LinkUi.Launch(args.Uri);
                    }
                };
                _core.NewWindowRequested += (_, args) =>
                {
                    args.Handled = true;
                    if (args.IsUserInitiated) LinkUi.Launch(args.Uri);
                };
                HtmlDownloads.Attach(_core,
                    uri => _mode == HtmlPreviewMode.Full && _document is { } current && current.Allows(uri, HtmlPreviewMode.Full, _page),
                    () => XamlRoot?.ContentIslandEnvironment?.AppWindowId,
                    message => _issue.Text = message);
                // UI tests: ZERUS_TEST_HTML_DOWNLOAD="<data: URL>|<name>" starts that download from the
                // loaded Full preview (the preview's own web content isn't reachable through UIA).
                if (App.Automation && Environment.GetEnvironmentVariable("ZERUS_TEST_HTML_DOWNLOAD") is { Length: > 0 } test && test.Split('|') is [var url, var file])
                {
                    _core.NavigationCompleted += async (_, args) =>
                    {
                        if (!args.IsSuccess || _mode != HtmlPreviewMode.Full || _core is null) return;
                        // data:/blob: through a download link; http(s) through a child frame (a top-level navigation is refused).
                        await _core.ExecuteScriptAsync(url.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                            ? "(() => { const f = document.createElement('iframe'); f.src = " + Quoted(url) + "; document.body.appendChild(f); })()"
                            : "(() => { const a = document.createElement('a'); a.href = " + Quoted(url) + "; a.download = " + Quoted(file) + "; document.body.appendChild(a); a.click(); })()");
                    };
                }
            }
            _core.Settings.IsScriptEnabled = mode == HtmlPreviewMode.Full;
            var name = Guid.NewGuid().ToString("N") + ".html";
            await File.WriteAllTextAsync(Path.Combine(_folder!, name), html, new System.Text.UTF8Encoding(false));
            _page = "https://" + Host + "/" + name;
            _core.Navigate(_page);
        }
        catch (Exception error) when (error is NoteOperationException || WebSurface.IsWebError(error))
        {
            _issue.Text = error is NoteOperationException ? error.Message : WebSurface.Unavailable(error);
        }
    }

    /// <summary>The chooser sheet (Only link / Safe preview / Full preview).</summary>
    public async Task ChooseAsync()
    {
        var panel = new StackPanel { Spacing = 10, MaxWidth = 520 };
        panel.Children.Add(new TextBlock { Text = Path.GetFileName(_path), Style = LinkUi.Style("BodyStrongTextBlockStyle"), IsTextSelectionEnabled = true });
        if (_approvalExpired) panel.Children.Add(LinkUi.Caption("This file changed since it was reviewed. Choose its preview again.", 1));
        if (_document is { } document)
        {
            panel.Children.Add(new TextBlock
            {
                Text = document.NeedsChoice
                    ? "This file contains scripts or external resources. Full preview can run its scripts and download files; external requests are limited to the origins below."
                    : "No scripts or external dependencies were detected.",
                TextWrapping = TextWrapping.Wrap,
            });
            if (document.Origins.Count > 0)
            {
                var origins = new StackPanel { Spacing = 4 };
                foreach (var origin in document.Origins) origins.Children.Add(new TextBlock { Text = origin, Style = LinkUi.Style("CaptionTextBlockStyle"), IsTextSelectionEnabled = true });
                panel.Children.Add(new ScrollViewer { Content = origins, MaxHeight = 160 });
            }
            if (!document.FullReady) panel.Children.Add(LinkUi.Caption("Full preview supports up to 128 external origins. Safe preview and Only link remain available.", 1));
        }
        else
        {
            panel.Children.Add(LinkUi.Caption(_issue.Text.Length > 0 ? _issue.Text : "Wait for this document to finish loading."));
        }
        var choices = new RadioButtons();
        var options = new (HtmlPreviewMode Mode, string Title, string Detail)[]
        {
            (HtmlPreviewMode.Link, "Only link the file", "Keep the connection without rendering HTML."),
            (HtmlPreviewMode.Safe, "Safe preview", "Render with scripts and external resources disabled."),
            (HtmlPreviewMode.Full, "Full preview", "Allow scripts, downloads and the reviewed external origins in an isolated preview."),
        };
        foreach (var (mode, title, detail) in options)
        {
            var label = new StackPanel();
            label.Children.Add(new TextBlock { Text = title });
            label.Children.Add(LinkUi.Caption(detail));
            var radio = new RadioButton { Content = label, Tag = mode, IsEnabled = mode == HtmlPreviewMode.Link || (_document is not null && (mode != HtmlPreviewMode.Full || _document.FullReady)) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(radio, title);
            choices.Items.Add(radio);
        }
        choices.SelectedIndex = _mode switch { HtmlPreviewMode.Safe => 1, HtmlPreviewMode.Full => 2, _ => 0 };
        panel.Children.Add(choices);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Choose HTML preview",
            Content = panel,
            PrimaryButtonText = "Use this preview",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        var result = await dialog.ShowAsync();
        var chosen = result == ContentDialogResult.Primary && (choices.SelectedItem as RadioButton)?.Tag is HtmlPreviewMode picked ? picked : (HtmlPreviewMode?)null;
        if (chosen is null)
        {
            if (_mode is null) await ApplyChoiceAsync(HtmlPreviewMode.Link);
            return;
        }
        await ApplyChoiceAsync(chosen.Value);
    }

    /// <summary><c>MacHTMLPreviewSession.choose</c>: re-reads the file and
    /// refuses when it changed during the review.</summary>
    public async Task ApplyChoiceAsync(HtmlPreviewMode mode)
    {
        if (mode != HtmlPreviewMode.Link)
        {
            if (_document is not { } document)
            {
                _issue.Text = "Only link is available until this HTML document can be reviewed.";
                return;
            }
            HtmlPreviewDocument current;
            try
            {
                current = await Task.Run(() => HtmlPreviewDocument.Load(_path));
            }
            catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
            {
                _issue.Text = error.Message;
                return;
            }
            if (current.Fingerprint != document.Fingerprint)
            {
                _document = current;
                _mode = null;
                _approvalExpired = true;
                _issue.Text = "This HTML file changed during review. Choose its preview again.";
                Render();
                return;
            }
        }
        Remember(mode switch { HtmlPreviewMode.Full => FullRecord(_document!), HtmlPreviewMode.Safe => "safe", _ => "link" });
        _mode = mode;
        _approvalExpired = false;
        _issue.Text = string.Empty;
        Render();
    }
}
