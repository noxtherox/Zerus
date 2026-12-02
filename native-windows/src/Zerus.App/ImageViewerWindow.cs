using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Zerus.App.Editor;

namespace Zerus.App;

/// <summary>
/// A zoomable image viewer (macOS MacZoomableImageView): pinch, Ctrl+wheel
/// or Ctrl+= / Ctrl+- zoom, Ctrl+9 fits the window, Ctrl+0 shows actual size.
/// </summary>
internal sealed partial class ImageViewerWindow : Window
{
    private readonly ScrollViewer _scroller;
    private readonly NoteImage _image;

    public ImageViewerWindow(NoteImage image, string title)
    {
        _image = image;
        Title = title;
        SystemBackdrop = new MicaBackdrop();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Zerus.ico"));
        var picture = new Image { Source = image.Bitmap, Stretch = Stretch.None };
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
        var root = new Grid { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x1C, 0x1C, 0x1C)) };
        root.Children.Add(_scroller);
        Content = root;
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
        var width = (int)Math.Clamp(_image.PixelWidth + 40, 480, 1600);
        var height = (int)Math.Clamp(_image.PixelHeight + 80, 360, 1000);
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(width * Math.Max(scale, 1)), (int)(height * Math.Max(scale, 1))));
        if (App.Automation) AppWindow.Show(activateWindow: false);
        else Activate();
    }

    private void Zoom(float factor) => _scroller.ChangeView(null, null, Math.Clamp(factor, _scroller.MinZoomFactor, _scroller.MaxZoomFactor));

    private void Fit()
    {
        if (_scroller.ViewportWidth <= 0 || _image.PixelWidth == 0) return;
        var scale = Content.XamlRoot?.RasterizationScale ?? 1;
        var fit = (float)Math.Min(_scroller.ViewportWidth / (_image.PixelWidth / scale), _scroller.ViewportHeight / (_image.PixelHeight / scale));
        Zoom(Math.Min(fit, 1));
    }
}
