using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Zerus.App;

/// <summary>
/// Hideable sidebar and the compact layout for narrow windows (macOS
/// <c>MacWorkspaceArrangement</c>). The title-bar button or Ctrl+Alt+S
/// hides or shows the sidebar (remembered on this PC). Below
/// <see cref="CompactWidth"/> the sidebar no longer fits beside the list and
/// note: the button then shows it as a drawer over them, closed by picking a
/// collection or clicking outside. The inspector likewise becomes an overlay
/// when the window is too narrow for it.
/// </summary>
public sealed partial class MainWindow
{
    private const double CompactWidth = 900;
    private bool _compactSidebarOpen;
    private Grid? _scrim;
    private bool _layingOut;

    private void InitializeLayout()
    {
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)(560 * scale);
        }
        _scrim = new Grid { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x30, 0, 0, 0)), Visibility = Visibility.Collapsed };
        Grid.SetRowSpan(_scrim, 2);
        Grid.SetColumnSpan(_scrim, 4);
        Canvas.SetZIndex(_scrim, 15);
        _scrim.Tapped += (_, _) => CloseOverlays();
        Workspace.Children.Add(_scrim);
        Workspace.SizeChanged += (_, _) => ApplyWorkspaceLayout();
        InspectorPane.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => ApplyWorkspaceLayout());
        AppTitleBar.SizeChanged += (_, _) => UpdateTitleBarPassthrough();
        SidebarToggleButton.Loaded += (_, _) => UpdateTitleBarPassthrough();
        if (Content is UIElement root)
        {
            var accelerator = new KeyboardAccelerator { Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, Key = VirtualKey.S };
            accelerator.Invoked += (_, args) =>
            {
                // Left Alt only: AltGr is reported as Ctrl+Alt.
                if (global::Zerus.App.Editor.BlockRow.IsDown(VirtualKey.RightMenu)) return;
                args.Handled = true;
                ToggleSidebar();
            };
            root.KeyboardAccelerators.Add(accelerator);
        }
    }

    private void SidebarToggle_Click(object sender, RoutedEventArgs e) => ToggleSidebar();

    private double WorkspaceWidth() =>
        Workspace.ActualWidth > 0 ? Workspace.ActualWidth
            : AppWindow.Size.Width / (GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0);

    /// <summary>MacWorkspaceView's sidebar button: hide an inline sidebar,
    /// show it when it fits, else toggle the drawer.</summary>
    private void ToggleSidebar()
    {
        if (WorkspaceWidth() >= CompactWidth)
        {
            _settings.SidebarHidden = !_settings.SidebarHidden;
            _settings.Save();
        }
        else
        {
            _compactSidebarOpen = !_compactSidebarOpen;
        }
        ApplyWorkspaceLayout();
    }

    private void CloseCompactSidebar()
    {
        if (_compactSidebarOpen && !_rebuildingSidebar)
        {
            _compactSidebarOpen = false;
            ApplyWorkspaceLayout();
        }
    }

    private void CloseOverlays()
    {
        _compactSidebarOpen = false;
        if (InspectorPane.Visibility == Visibility.Visible && InspectorColumn.Width.Value == 0)
        {
            ShowInspector(false);
        }
        ApplyWorkspaceLayout();
    }

    /// <summary>Places the sidebar and inspector inline, as overlays, or hidden for the current width.</summary>
    private void ApplyWorkspaceLayout()
    {
        if (_layingOut || _scrim is null) return;
        _layingOut = true;
        try
        {
            var width = WorkspaceWidth();
            var compact = width < CompactWidth;
            if (!compact) _compactSidebarOpen = false;
            var inline = !compact && !_settings.SidebarHidden;
            Workspace.ColumnDefinitions[0].Width = new GridLength(inline ? 240 : 0);
            Workspace.ColumnDefinitions[1].Width = new GridLength(width < 720 ? 260 : 340);
            var drawer = compact && _compactSidebarOpen;
            Place(SidebarPane, inline || drawer, drawer, column: 0, span: drawer ? 4 : 1, Math.Min(280, width), HorizontalAlignment.Left);
            SidebarToggleButton.Opacity = inline || drawer ? 1 : 0.7;

            var inspectorOpen = InspectorPane.Visibility == Visibility.Visible;
            var inspectorOverlay = inspectorOpen && width < (inline ? 1100 : 860);
            InspectorColumn.Width = new GridLength(inspectorOpen && !inspectorOverlay ? 300 : 0);
            Place(InspectorPane, null, inspectorOverlay, column: inspectorOverlay ? 1 : 3, span: inspectorOverlay ? 3 : 1, Math.Min(320, width), HorizontalAlignment.Right);
            _scrim.Visibility = drawer || inspectorOverlay ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _layingOut = false;
        }
    }

    /// <summary>Docks a pane in its column, or floats it over the workspace.</summary>
    private static void Place(FrameworkElement pane, bool? visible, bool overlay, int column, int span, double width, HorizontalAlignment side)
    {
        if (visible is { } shown) pane.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumn(pane, column);
        Grid.SetColumnSpan(pane, span);
        pane.Width = overlay ? width : double.NaN;
        pane.HorizontalAlignment = overlay ? side : HorizontalAlignment.Stretch;
        Canvas.SetZIndex(pane, overlay ? 20 : 0);
        var background = overlay ? global::Zerus.App.Editor.BlockRow.Brush("SolidBackgroundFillColorBaseBrush") : null;
        switch (pane)
        {
            case Panel panel: panel.Background = background; break;
            case Control control: control.Background = background; break;
        }
    }

    /// <summary>The drawn title bar drags the window; the sidebar button must
    /// stay clickable, so it is a pass-through region.</summary>
    private void UpdateTitleBarPassthrough()
    {
        if (SidebarToggleButton.XamlRoot is not { } root || SidebarToggleButton.ActualWidth <= 0) return;
        var scale = root.RasterizationScale;
        var bounds = SidebarToggleButton.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, SidebarToggleButton.ActualWidth, SidebarToggleButton.ActualHeight));
        var rect = new Windows.Graphics.RectInt32((int)Math.Round(bounds.X * scale), (int)Math.Round(bounds.Y * scale), (int)Math.Round(bounds.Width * scale), (int)Math.Round(bounds.Height * scale));
        try
        {
            InputNonClientPointerSource.GetForWindowId(AppWindow.Id).SetRegionRects(NonClientRegionKind.Passthrough, new[] { rect });
        }
        catch (Exception error) when (error is ArgumentException or System.Runtime.InteropServices.COMException)
        {
            App.Log(error);
        }
    }
}
