using System.Text.Json.Serialization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Windows.Graphics;
using Zerus.App.Models;

namespace Zerus.App;

/// <summary>
/// Window restoration (macOS restores each window's frame): every main
/// window remembers its size, position and maximized state on this PC, in
/// <c>windows.json</c> in the device folder (<c>ZERUS_DEVICE_DIR</c> under
/// automation, where nothing is stored without it). Windows are numbered in
/// the order they open; the n-th open window reuses the n-th saved frame.
/// A frame that is no longer on any display is ignored.
/// </summary>
public sealed partial class MainWindow
{
    private int _placementSlot = -1;
    private RectInt32? _normalBounds;
    private bool _maximizeOnShow;
    private bool _maximized;
    private DispatcherQueueTimer? _placementTimer;

    private static string? PlacementPath => DeviceStore.PathFor("windows.json");

    /// <summary>Restores this window's saved frame (call after the default size is set).</summary>
    private void InitializePlacement()
    {
        var used = App.OpenWindows.OfType<MainWindow>().Where(window => !ReferenceEquals(window, this)).Select(window => window._placementSlot).ToHashSet();
        _placementSlot = Enumerable.Range(0, used.Count + 1).First(slot => !used.Contains(slot));
        if (DeviceStore.Read(PlacementPath, WindowPlacementJsonContext.Default.WindowPlacements) is { } saved
            && _placementSlot < saved.Windows.Count && saved.Windows[_placementSlot] is { Width: > 0, Height: > 0 } frame)
        {
            var bounds = new RectInt32(frame.X, frame.Y, frame.Width, frame.Height);
            if (DisplayArea.GetFromRect(bounds, DisplayAreaFallback.None) is not null)
            {
                AppWindow.MoveAndResize(bounds);
                _normalBounds = bounds;
            }
            _maximizeOnShow = frame.Maximized;
            _maximized = frame.Maximized;
        }
        _normalBounds ??= new RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
        _placementTimer = DispatcherQueue.CreateTimer();
        _placementTimer.Interval = TimeSpan.FromMilliseconds(400);
        _placementTimer.IsRepeating = false;
        _placementTimer.Tick += (_, _) => SavePlacement();
        AppWindow.Changed += OnPlacementChanged;
        Closed += (_, _) =>
        {
            _placementTimer?.Stop();
            SavePlacement();
        };
    }

    private void OnPlacementChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter) return;
        if (args.DidVisibilityChange && sender.IsVisible && _maximizeOnShow)
        {
            _maximizeOnShow = false;
            presenter.Maximize();
            return;
        }
        if (!(args.DidSizeChange || args.DidPositionChange || args.DidPresenterChange)) return;
        switch (presenter.State)
        {
            case OverlappedPresenterState.Restored:
                _normalBounds = new RectInt32(sender.Position.X, sender.Position.Y, sender.Size.Width, sender.Size.Height);
                _maximized = false;
                break;
            case OverlappedPresenterState.Maximized:
                _maximized = true;
                break;
            default:
                // Minimized: keep the last frame and state.
                return;
        }
        if (sender.IsVisible)
        {
            _placementTimer?.Stop();
            _placementTimer?.Start();
        }
    }

    private void SavePlacement()
    {
        if (_placementSlot < 0 || _normalBounds is not { } bounds || PlacementPath is not { } path) return;
        var state = DeviceStore.Read(path, WindowPlacementJsonContext.Default.WindowPlacements) ?? new WindowPlacements();
        while (state.Windows.Count <= _placementSlot) state.Windows.Add(new WindowPlacement());
        state.Windows[_placementSlot] = new WindowPlacement { X = bounds.X, Y = bounds.Y, Width = bounds.Width, Height = bounds.Height, Maximized = _maximized };
        DeviceStore.Write(path, state, WindowPlacementJsonContext.Default.WindowPlacements);
    }
}

/// <summary>Saved main-window frames, in window opening order.</summary>
internal sealed class WindowPlacements
{
    public int Version { get; set; } = 1;
    public List<WindowPlacement> Windows { get; set; } = [];
}

/// <summary>A window's restored (not maximized) frame in physical screen
/// pixels, and whether it was maximized.</summary>
internal sealed class WindowPlacement
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Maximized { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(WindowPlacements))]
internal sealed partial class WindowPlacementJsonContext : JsonSerializerContext;
