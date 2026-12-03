using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Zerus.Core.Search;

namespace Zerus.App.Links;

/// <summary>
/// The PDF reader (<c>MacPDFView</c>/<c>MacPDFReader</c>). Unencrypted files
/// show in WebView2's PDF viewer (page navigation, zoom, rotation, printing
/// and its own highlighted Ctrl+F search). The bar above adds the Mac's
/// "Find in PDF" with Match case over PdfPig's page text (Zerus.Core
/// <see cref="PdfFind"/>): matches are counted and Previous/Next go to each
/// match's page. The built-in viewer has no API to highlight them, so while
/// Find in PDF has matches the pages are drawn with Windows.Data.Pdf and the
/// matches highlighted (<see cref="PdfHighlights"/>; the current one
/// stronger, like the Mac); clearing the search returns to the viewer.
/// A PDF that needs a password shows the Mac's unlock panel instead of the
/// viewer's own prompt; once unlocked, Windows.Data.Pdf renders its pages
/// here (the password stays in memory for this preview, and the file stays
/// encrypted). Navigation away from the file is refused.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The search's CancellationTokenSource has no timer; it is cancelled on Unloaded.")]
internal sealed partial class PdfView : UserControl
{
    private const int WrongPassword = unchecked((int)0x8007052B);
    private readonly WebView2 _view = new();
    private readonly Grid _surface = new();
    private readonly TextBlock _status = LinkUi.Caption(string.Empty);
    private readonly TextBox _query = new() { PlaceholderText = "Find in PDF", Width = 240 };
    private readonly CheckBox _matchCase = new() { Content = "Match case", MinWidth = 0 };
    private readonly Button _previous;
    private readonly Button _next;
    private readonly TextBlock _searchStatus = new() { Style = LinkUi.Style("CaptionTextBlockStyle"), Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
    private readonly NumberBox _page = new() { Minimum = 1, Value = 1, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, MinWidth = 110, Header = null };
    private readonly TextBlock _pageCount = new() { Style = LinkUi.Style("CaptionTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _hint = new() { Text = "Zoom, highlighted search (Ctrl+F) and printing are in the reader's toolbar.", Style = LinkUi.Style("CaptionTextBlockStyle"), Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _findBar = new() { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Thickness(8, 6, 8, 2) };
    private readonly StackPanel _pageBar = new() { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Thickness(8, 2, 8, 4) };
    private readonly string _path;
    private readonly string _uri;
    private CoreWebView2? _core;
    private PageRenderer? _renderer;
    private string? _password;
    // The pages drawn for highlighted matches in place of the viewer (unlocked files).
    private bool _findView;
    private List<List<PdfBox>>? _boxes;
    private bool _loaded;
    private bool _locked;
    private Task<PdfPages>? _pages;
    private CancellationTokenSource? _search;
    private List<PdfMatch> _matches = [];
    private int _matchIndex = -1;
    private bool _searching;
    private bool _hasQuery;

    public PdfView(string path)
    {
        _path = path;
        _uri = new Uri(path).AbsoluteUri;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_query, "Find in PDF");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_page, "Page");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(_searchStatus, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        _previous = LinkUi.IconButton("", "Previous match", () => MoveMatch(-1));
        _next = LinkUi.IconButton("", "Next match", () => MoveMatch(1));
        _query.TextChanged += (_, _) => QueueSearch();
        _query.KeyDown += (_, args) =>
        {
            if (args.Key != Windows.System.VirtualKey.Enter) return;
            args.Handled = true;
            MoveMatch(1);
        };
        _matchCase.Checked += (_, _) => QueueSearch();
        _matchCase.Unchecked += (_, _) => QueueSearch();
        _findBar.Children.Add(_query);
        _findBar.Children.Add(_matchCase);
        _findBar.Children.Add(_previous);
        _findBar.Children.Add(_next);
        _findBar.Children.Add(_searchStatus);
        var go = LinkUi.Button("Go to page", () => GoToPage((int)Math.Max(1, double.IsNaN(_page.Value) ? 1 : _page.Value)));
        _pageBar.Children.Add(_page);
        _pageBar.Children.Add(_pageCount);
        _pageBar.Children.Add(go);
        _pageBar.Children.Add(_hint);
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(_findBar);
        Grid.SetRow(_pageBar, 1);
        layout.Children.Add(_pageBar);
        var status = new Border { Child = _status, Padding = new Thickness(8, 0, 8, 2) };
        Grid.SetRow(status, 2);
        layout.Children.Add(status);
        Grid.SetRow(_surface, 3);
        layout.Children.Add(_surface);
        Content = layout;
        UpdateFindControls();
        Loaded += async (_, _) => await LoadAsync();
        Unloaded += (_, _) =>
        {
            _search?.Cancel();
            _view.Close();
            _renderer?.Release();
        };
    }

    public string Path => _path;

    private async Task LoadAsync()
    {
        if (_loaded) return;
        _loaded = true;
        _pages = Task.Run(() => PdfFind.ReadPages(_path));
        var pages = await _pages;
        if (pages.Status == PdfPagesStatus.Locked && await NeedsPasswordAsync())
        {
            ShowLock();
            return;
        }
        if (pages.Status == PdfPagesStatus.Ready) _pageCount.Text = "of " + pages.Texts.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        await ShowViewerAsync();
    }

    /// <summary>PdfPig refuses some encryption it cannot read; Windows.Data.Pdf decides whether a password is really needed.</summary>
    private async Task<bool> NeedsPasswordAsync()
    {
        try
        {
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(_path);
            await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file);
            return false;
        }
        catch (Exception error) when (error.HResult == WrongPassword)
        {
            return true;
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private async Task ShowViewerAsync()
    {
        _surface.Children.Clear();
        _surface.Children.Add(_view);
        try
        {
            var core = _core = await WebSurface.PrepareAsync(_view);
            core.NavigationStarting += (_, args) =>
            {
                var target = args.Uri.Split('#')[0].Split('?')[0];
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

    // ---- Password (MacPDFView's locked state) ----

    private void ShowLock()
    {
        _locked = true;
        UpdateFindControls();
        var password = new PasswordBox { PlaceholderText = "PDF password", Width = 300 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(password, "PDF password");
        var issue = new TextBlock { Style = LinkUi.Style("BodyTextBlockStyle"), Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Red), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Visibility = Visibility.Collapsed };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(issue, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        Button? unlock = null;
        async void Attempt()
        {
            if (password.Password.Length == 0 || !unlock!.IsEnabled) return;
            var attempt = password.Password;
            password.Password = string.Empty;
            unlock.IsEnabled = false;
            var problem = await UnlockAsync(attempt);
            if (problem is null) return;
            issue.Text = problem;
            issue.Visibility = Visibility.Visible;
            if (!App.Automation) password.Focus(FocusState.Programmatic);
        }
        unlock = LinkUi.Button("Unlock PDF", Attempt, accent: true);
        unlock.HorizontalAlignment = HorizontalAlignment.Center;
        unlock.IsEnabled = false;
        password.PasswordChanged += (_, _) => unlock.IsEnabled = password.Password.Length > 0;
        password.KeyDown += (_, args) =>
        {
            if (args.Key != Windows.System.VirtualKey.Enter) return;
            args.Handled = true;
            Attempt();
        };
        var panel = new StackPanel { Spacing = 14, MaxWidth = 380, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(24) };
        panel.Children.Add(new FontIcon { Glyph = "", FontSize = 40, Opacity = 0.6 });
        panel.Children.Add(new TextBlock { Text = "This PDF requires a password", Style = LinkUi.Style("SubtitleTextBlockStyle"), HorizontalAlignment = HorizontalAlignment.Center });
        panel.Children.Add(password);
        panel.Children.Add(unlock);
        panel.Children.Add(issue);
        var note = LinkUi.Caption("The password is used only for this open preview. The original PDF stays encrypted.");
        note.TextAlignment = TextAlignment.Center;
        panel.Children.Add(note);
        _surface.Children.Clear();
        _surface.Children.Add(panel);
        if (!App.Automation) password.Loaded += (_, _) => password.Focus(FocusState.Programmatic);
    }

    /// <returns>Null once unlocked, else the Mac's message.</returns>
    private async Task<string?> UnlockAsync(string password)
    {
        Windows.Data.Pdf.PdfDocument document;
        try
        {
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(_path);
            document = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file, password);
        }
        catch (Exception error) when (error.HResult == WrongPassword)
        {
            return "The password did not unlock this PDF. Try again.";
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "This PDF could not be opened.";
        }
        _locked = false;
        _password = password;
        _pages = Task.Run(() => PdfFind.ReadPages(_path, password));
        _renderer = new PageRenderer(document, page => _page.Value = page);
        _pageCount.Text = "of " + document.PageCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _hint.Text = "Ctrl+mouse wheel zooms.";
        _surface.Children.Clear();
        _surface.Children.Add(_renderer.View);
        UpdateFindControls();
        QueueSearch();
        return null;
    }

    // ---- Find in PDF (MacPDFReader.search) ----

    private void QueueSearch()
    {
        _search?.Cancel();
        var cancellation = _search = new CancellationTokenSource();
        _matches = [];
        _boxes = null;
        _matchIndex = -1;
        _searching = false;
        _hasQuery = false;
        UpdateFindControls();
        _renderer?.Highlight(null, [], -1);
        if (_locked) return;
        var query = _query.Text;
        var matchCase = _matchCase.IsChecked == true;
        if (_findView && !PdfFind.IsSearchable(PdfFind.NormalizeQuery(query, matchCase))) LinkUi.Fire(LeaveFindViewAsync());
        LinkUi.Fire(SearchAsync(query, matchCase, cancellation.Token));
    }

    private async Task SearchAsync(string query, bool matchCase, CancellationToken cancellation)
    {
        try
        {
            await Task.Delay(250, cancellation);
            if (!PdfFind.IsSearchable(PdfFind.NormalizeQuery(query, matchCase)) || _pages is null) return;
            _hasQuery = true;
            _searching = true;
            UpdateFindControls();
            var pages = await _pages;
            cancellation.ThrowIfCancellationRequested();
            if (pages.Status != PdfPagesStatus.Ready)
            {
                _searching = false;
                UpdateFindControls();
                _searchStatus.Text = pages.Status == PdfPagesStatus.Locked && _renderer is null ? "Unlock the PDF to find its text." : "This PDF's text can't be searched.";
                return;
            }
            var found = await Task.Run(() => PdfFind.Search(pages.Texts, query, matchCase, cancellation), cancellation);
            cancellation.ThrowIfCancellationRequested();
            var password = _password;
            var boxes = found.Count == 0 ? null : await Task.Run(() => PdfHighlights.Locate(_path, password, pages.Texts, found, cancellation), cancellation);
            cancellation.ThrowIfCancellationRequested();
            _matches = found;
            _boxes = boxes;
            _searching = false;
            if (boxes is not null && _renderer is null) await EnterFindViewAsync();
            cancellation.ThrowIfCancellationRequested();
            UpdateFindControls();
            if (_matchIndex == -1) MoveMatch(1);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void MoveMatch(int direction)
    {
        if (_matches.Count == 0) return;
        _matchIndex = (_matchIndex + direction + _matches.Count) % _matches.Count;
        UpdateFindControls();
        _renderer?.Highlight(_boxes, _matches, _matchIndex);
        GoToPage(_matches[_matchIndex].Page);
        if (_renderer is not null && _boxes is { } boxes && _matchIndex < boxes.Count && boxes[_matchIndex].Count > 0)
        {
            _renderer.Reveal(_matches[_matchIndex].Page, boxes[_matchIndex][0]);
        }
    }

    /// <summary>Draws an unlocked file's pages with Windows.Data.Pdf so its
    /// matches can be highlighted (the viewer can't show them).</summary>
    private async Task EnterFindViewAsync()
    {
        if (_renderer is not null || _locked) return;
        Windows.Data.Pdf.PdfDocument document;
        try
        {
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(_path);
            document = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file);
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return;
        }
        if (_renderer is not null) return;
        _findView = true;
        _renderer = new PageRenderer(document, page => _page.Value = page);
        _hint.Text = "Showing highlighted matches. Clear Find in PDF to return to the reader.";
        _surface.Children.Clear();
        _surface.Children.Add(_renderer.View);
    }

    /// <summary>Back to the viewer once the search is cleared.</summary>
    private async Task LeaveFindViewAsync()
    {
        if (!_findView) return;
        _findView = false;
        _renderer?.Release();
        _renderer = null;
        _hint.Text = "Zoom, highlighted search (Ctrl+F) and printing are in the reader's toolbar.";
        _surface.Children.Clear();
        _surface.Children.Add(_view);
        await Task.CompletedTask;
        var number = ((int)Math.Max(1, double.IsNaN(_page.Value) ? 1 : _page.Value)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        _core?.Navigate(_uri + "?page=" + number + "#page=" + number);
    }

    private void UpdateFindControls()
    {
        _findBar.Opacity = _locked ? 0.5 : 1;
        _query.IsEnabled = !_locked;
        _matchCase.IsEnabled = !_locked;
        _page.IsEnabled = !_locked;
        foreach (var child in _pageBar.Children) if (child is Control control) control.IsEnabled = !_locked;
        _previous.IsEnabled = _next.IsEnabled = !_locked && _matches.Count > 0;
        var text = PdfFind.Status(_searching, _hasQuery, _matches.Count, _matchIndex);
        if (!_searching && _matchIndex >= 0 && _matchIndex < _matches.Count)
        {
            text += " · page " + _matches[_matchIndex].Page.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        _searchStatus.Text = text;
    }

    private void GoToPage(int page)
    {
        _page.Value = page;
        if (_renderer is not null)
        {
            _renderer.Show(page);
            return;
        }
        // The viewer ignores a same-document "#page=" change, so a query
        // (the same file) makes it a new load that opens at that page.
        var number = page.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _core?.Navigate(_uri + "?page=" + number + "#page=" + number);
    }

    /// <summary>
    /// Pages of an unlocked PDF (Windows.Data.Pdf), rendered as they scroll into
    /// view and released when far away, so long documents stay small in memory.
    /// </summary>
    private sealed class PageRenderer
    {
        private const double Gap = 12;
        private readonly Windows.Data.Pdf.PdfDocument _document;
        private readonly Action<int> _pageChanged;
        private readonly StackPanel _pages = new() { Spacing = Gap, Padding = new Thickness(16), HorizontalAlignment = HorizontalAlignment.Center };
        private readonly List<Border> _frames = [];
        private readonly HashSet<int> _rendered = [];
        private readonly HashSet<int> _rendering = [];
        private readonly List<Canvas> _overlays = [];
        private List<List<PdfBox>>? _boxes;
        private List<PdfMatch> _matches = [];
        private int _current = -1;
        private bool _released;

        public PageRenderer(Windows.Data.Pdf.PdfDocument document, Action<int> pageChanged)
        {
            _document = document;
            _pageChanged = pageChanged;
            for (uint index = 0; index < document.PageCount; index++)
            {
                using var page = document.GetPage(index);
                var frame = new Border
                {
                    Width = page.Size.Width,
                    Height = page.Size.Height,
                    Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White),
                    BorderBrush = LinkUi.Brush("CardStrokeColorDefaultBrush"),
                    BorderThickness = new Thickness(1),
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(frame, "Page " + (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
                var overlay = new Canvas { IsHitTestVisible = false };
                frame.Child = Layer(null, overlay);
                _overlays.Add(overlay);
                _frames.Add(frame);
                _pages.Children.Add(frame);
            }
            View = new ScrollViewer
            {
                Content = _pages,
                ZoomMode = ZoomMode.Enabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollMode = ScrollMode.Auto,
                MinZoomFactor = 0.25f,
                MaxZoomFactor = 4f,
            };
            View.ViewChanged += (_, _) => Refresh();
            View.SizeChanged += (_, _) => Refresh();
        }

        public ScrollViewer View { get; }

        public void Show(int page)
        {
            if (page < 1 || page > _frames.Count) return;
            View.UpdateLayout();
            var top = _frames[page - 1].TransformToVisual(_pages).TransformPoint(default).Y;
            View.ChangeView(null, top * View.ZoomFactor, null, disableAnimation: true);
            Refresh();
        }

        public void Release()
        {
            _released = true;
            foreach (var frame in _frames) frame.Child = null;
        }

        /// <summary>A page: its rendered image (when in view) under the highlights.</summary>
        private static Grid Layer(UIElement? image, Canvas overlay)
        {
            var grid = new Grid();
            if (image is not null) grid.Children.Add(image);
            grid.Children.Add(overlay);
            return grid;
        }

        /// <summary>Highlights every match; <paramref name="current"/> stronger.</summary>
        public void Highlight(List<List<PdfBox>>? boxes, List<PdfMatch> matches, int current)
        {
            _boxes = boxes;
            _matches = matches;
            _current = current;
            for (var index = 0; index < _overlays.Count; index++) Draw(index);
        }

        /// <summary>Scrolls so a highlighted match is in view.</summary>
        public void Reveal(int page, PdfBox box)
        {
            if (page < 1 || page > _frames.Count) return;
            View.UpdateLayout();
            var frame = _frames[page - 1];
            var top = frame.TransformToVisual(_pages).TransformPoint(default).Y + box.Top * frame.Height;
            View.ChangeView(null, Math.Max(0, (top - 80) * View.ZoomFactor), null, disableAnimation: true);
        }

        private void Draw(int index)
        {
            var overlay = _overlays[index];
            overlay.Children.Clear();
            if (_boxes is null) return;
            var frame = _frames[index];
            for (var match = 0; match < _matches.Count && match < _boxes.Count; match++)
            {
                if (_matches[match].Page != index + 1) continue;
                var current = match == _current;
                foreach (var box in _boxes[match])
                {
                    var mark = new Microsoft.UI.Xaml.Shapes.Rectangle
                    {
                        Width = Math.Max(2, box.Width * frame.Width) + 2,
                        Height = Math.Max(2, box.Height * frame.Height) + 2,
                        Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(current ? Windows.UI.Color.FromArgb(0x80, 0xFF, 0x9F, 0x0A) : Windows.UI.Color.FromArgb(0x60, 0xFF, 0xE0, 0x30)),
                        RadiusX = 2,
                        RadiusY = 2,
                    };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(mark, current ? "Current match" : "Match");
                    Canvas.SetLeft(mark, box.Left * frame.Width - 1);
                    Canvas.SetTop(mark, box.Top * frame.Height - 1);
                    overlay.Children.Add(mark);
                }
            }
        }

        private void Refresh()
        {
            if (_released || _frames.Count == 0) return;
            var zoom = View.ZoomFactor;
            var top = View.VerticalOffset / zoom;
            var bottom = top + View.ViewportHeight / zoom;
            var y = _pages.Padding.Top;
            var first = -1;
            for (var index = 0; index < _frames.Count; index++)
            {
                var height = _frames[index].Height;
                var visible = y + height >= top - 1200 && y <= bottom + 1200;
                if (first == -1 && y + height > top + 1) first = index;
                if (visible) LinkUi.Fire(RenderAsync(index));
                else if (_rendered.Remove(index)) _frames[index].Child = Layer(null, Detach(index));
                y += height + Gap;
            }
            if (first >= 0) _pageChanged(first + 1);
        }

        /// <summary>The page's highlight layer, taken out of its old frame content.</summary>
        private Canvas Detach(int index)
        {
            var overlay = _overlays[index];
            if (overlay.Parent is Panel parent) parent.Children.Remove(overlay);
            return overlay;
        }

        private async Task RenderAsync(int index)
        {
            if (_rendered.Contains(index) || !_rendering.Add(index)) return;
            try
            {
                using var page = _document.GetPage((uint)index);
                using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                var scale = Math.Max(1.0, View.XamlRoot?.RasterizationScale ?? 1.0) * 2;
                await page.RenderToStreamAsync(stream, new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = (uint)Math.Ceiling(page.Size.Width * scale) });
                if (_released) return;
                var bitmap = new BitmapImage();
                stream.Seek(0);
                await bitmap.SetSourceAsync(stream);
                if (_released) return;
                _frames[index].Child = Layer(new Image { Source = bitmap, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform }, Detach(index));
                _rendered.Add(index);
            }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException or IOException or ArgumentException)
            {
                _frames[index].Child = new TextBlock { Text = "This page couldn't be shown.", Margin = new Thickness(16), Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Black) };
            }
            finally
            {
                _rendering.Remove(index);
            }
        }
    }
}
