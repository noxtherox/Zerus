using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Zerus.App.Editor;

namespace Zerus.App;

/// <summary>
/// A zoomable image viewer (macOS MacZoomableImageView / MacImagePreviewPanel):
/// pinch, Ctrl+wheel, double-click or Ctrl+= / Ctrl+- zoom, Ctrl+9 fits the
/// window, Ctrl+0 shows actual size. The bar below has Zoom out, the zoom
/// percentage, Zoom in, Fit, Actual Size and Done (Esc).
/// </summary>
internal sealed partial class ImageViewerWindow : Window
{
    private readonly ScrollViewer _scroller;
    private readonly NoteImage _image;
    private readonly TextBlock _percent = new() { MinWidth = 44, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

    public ImageViewerWindow(NoteImage image, string title)
    {
        _image = image;
        Title = title;
        SystemBackdrop = new MicaBackdrop();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Zerus.ico"));
        // Centred while smaller than the window (MacCenteringClipView).
        var picture = new Image { Source = image.Bitmap, Stretch = Stretch.None, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _scroller = new ScrollViewer
        {
            Content = picture,
            ZoomMode = ZoomMode.Enabled,
            MinZoomFactor = 0.1f, // ScrollViewer rejects less than 0.1 (E_INVALIDARG)
            MaxZoomFactor = 8,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollMode = ScrollMode.Auto,
        };
        _scroller.ViewChanged += (_, _) => ShowZoom();
        // Double-click toggles between fitting the window and actual size.
        picture.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            if (Math.Abs(_scroller.ZoomFactor - 1) < 0.01f) Fit();
            else Zoom(1);
        };
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var stage = new Grid { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x1C, 0x1C, 0x1C)) };
        stage.Children.Add(_scroller);
        root.Children.Add(stage);
        var bar = new Grid
        {
            Padding = new Thickness(16, 10, 16, 10),
            ColumnSpacing = 8,
        };
        // Zoom out, percentage, Zoom in, Fit, Actual Size, the hint (trimmed first), Done.
        for (var i = 0; i < 5; i++) bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        void Add(FrameworkElement element, int column)
        {
            Grid.SetColumn(element, column);
            bar.Children.Add(element);
        }
        Button Glyph(string glyph, string name, string tip, Action action)
        {
            var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 14 }, Padding = new Thickness(8, 5, 8, 5) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, tip);
            button.Click += (_, _) => action();
            return button;
        }
        Button Text(string text, string tip, Action action)
        {
            var button = new Button { Content = text };
            ToolTipService.SetToolTip(button, tip);
            button.Click += (_, _) => action();
            return button;
        }
        Add(Glyph("", "Zoom out", "Zoom out (Ctrl+−)", () => Zoom(_scroller.ZoomFactor / 1.25f)), 0);
        Add(_percent, 1);
        Add(Glyph("", "Zoom in", "Zoom in (Ctrl+=)", () => Zoom(_scroller.ZoomFactor * 1.25f)), 2);
        Add(Text("Fit", "Fit to window (Ctrl+9)", Fit), 3);
        Add(Text("Actual Size", "Actual size (Ctrl+0)", () => Zoom(1)), 4);
        Add(new TextBlock
        {
            Text = "Pinch, Ctrl+scroll or double-click to zoom",
            FontSize = 12,
            Opacity = 0.7,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        }, 5);
        var done = Text("Done", "Close (Esc)", Close);
        done.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        Add(done, 6);
        Grid.SetRow(bar, 1);
        root.Children.Add(bar);
        Content = root;
        ShowZoom();
        void Shortcut(VirtualKey key, Action action)
        {
            var accelerator = new KeyboardAccelerator { Modifiers = VirtualKeyModifiers.Control, Key = key };
            accelerator.Invoked += (_, args) =>
            {
                args.Handled = true;
                action();
            };
            root.KeyboardAccelerators.Add(accelerator);
        }
        Shortcut((VirtualKey)187, () => Zoom(_scroller.ZoomFactor * 1.25f)); // Ctrl+=
        Shortcut(VirtualKey.Add, () => Zoom(_scroller.ZoomFactor * 1.25f));
        Shortcut((VirtualKey)189, () => Zoom(_scroller.ZoomFactor / 1.25f)); // Ctrl+-
        Shortcut(VirtualKey.Subtract, () => Zoom(_scroller.ZoomFactor / 1.25f));
        Shortcut(VirtualKey.Number9, Fit);
        Shortcut(VirtualKey.Number0, () => Zoom(1));
        var escape = new KeyboardAccelerator { Key = VirtualKey.Escape };
        escape.Invoked += (_, args) =>
        {
            args.Handled = true;
            Close();
        };
        root.KeyboardAccelerators.Add(escape);
        root.Loaded += (_, _) => Fit();
    }

    public void Show()
    {
        var scale = Content.XamlRoot?.RasterizationScale ?? 1;
        var width = (int)Math.Clamp(_image.PixelWidth + 40, 640, 1600);
        var height = (int)Math.Clamp(_image.PixelHeight + 80, 360, 1000);
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(width * Math.Max(scale, 1)), (int)(height * Math.Max(scale, 1))));
        if (App.Automation) AppWindow.Show(activateWindow: false);
        else Activate();
    }

    private void Zoom(float factor)
    {
        // Zoom around the centre of the view, as the Mac's setMagnification(centeredAt:).
        var target = Math.Clamp(factor, _scroller.MinZoomFactor, _scroller.MaxZoomFactor);
        var ratio = target / _scroller.ZoomFactor;
        var x = (_scroller.HorizontalOffset + _scroller.ViewportWidth / 2) * ratio - _scroller.ViewportWidth / 2;
        var y = (_scroller.VerticalOffset + _scroller.ViewportHeight / 2) * ratio - _scroller.ViewportHeight / 2;
        _scroller.ChangeView(Math.Max(0, x), Math.Max(0, y), target);
    }

    private void ShowZoom() => _percent.Text = string.Create(System.Globalization.CultureInfo.CurrentCulture, $"{Math.Round(_scroller.ZoomFactor * 100):0}%");

    private void Fit()
    {
        if (_scroller.ViewportWidth <= 0 || _image.PixelWidth == 0) return;
        var scale = Content.XamlRoot?.RasterizationScale ?? 1;
        var fit = (float)Math.Min(_scroller.ViewportWidth / (_image.PixelWidth / scale), _scroller.ViewportHeight / (_image.PixelHeight / scale));
        Zoom(Math.Min(fit, 1));
    }
}
