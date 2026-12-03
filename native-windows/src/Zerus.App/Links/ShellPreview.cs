using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Zerus.App.Links;

/// <summary>
/// Windows preview handlers (<c>IPreviewHandler</c>, the shell's Quick Look
/// equivalent) for documents Zerus does not render itself, such as Word,
/// Excel, PowerPoint and fonts. Only handlers that run in their own process
/// are used: the handler is created with <c>CLSCTX_LOCAL_SERVER</c>, which
/// starts the shell's isolated surrogate (<c>prevhost.exe</c>, low integrity
/// unless the handler opts out) or the vendor's own server. An in-process-only
/// handler is never loaded into Zerus, and its file keeps the "Open
/// externally" card. The file is handed over as a read-only stream when the
/// handler accepts one, so it cannot be changed through the preview.
/// COM is called through vtable function pointers (AOT-safe, like OpenWith).
/// The preview draws into a child window, so it is shown only in the
/// document preview window, where no XAML flyout or dialog overlaps it.
/// </summary>
internal static unsafe class ShellPreview
{
    internal const string HandlerKey = "{8895b1c6-b41f-4c1c-a562-0d564250836f}";
    private static readonly Guid PreviewHandlerId = new("8895b1c6-b41f-4c1c-a562-0d564250836f");
    private static readonly Guid InitializeWithStreamId = new("b824b49d-22ac-4161-ac8a-9916e8fa3f7f");
    private static readonly Guid InitializeWithFileId = new("b7d14566-0509-4cce-a71f-0a554233bd9b");
    private static readonly Guid InitializeWithItemId = new("7f73be3f-fb79-493c-a6c7-7ee14e245841");
    private static readonly Guid ShellItemId = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
    private static readonly Guid VisualsId = new("196bf9a5-b346-4ef0-aa1e-5dcdb76768b1");

    private const int AssocShellExtension = 16;
    private const uint ClsctxLocalServer = 0x4;
    private const uint StgmRead = 0;
    private const uint StgmShareDenyWrite = 0x20;

    /// <summary>The out-of-process preview handler registered for the file's
    /// type, or null (no handler, or one that would load into Zerus).</summary>
    public static Guid? Handler(string path)
    {
        var extension = Path.GetExtension(path);
        if (extension.Length < 2) return null;
        char* buffer = stackalloc char[64];
        uint size = 64;
        if (AssocQueryStringW(0, AssocShellExtension, extension, HandlerKey, buffer, ref size) < 0) return null;
        if (!Guid.TryParse(new string(buffer), out var clsid)) return null;
        return OutOfProcess(clsid) ? clsid : null;
    }

    public static bool Available(string path) => File.Exists(path) && Handler(path) is not null;

    /// <summary>Registered to run outside the caller: a surrogate AppID (prevhost)
    /// or a LocalServer32. In-process-only handlers are refused.</summary>
    private static bool OutOfProcess(Guid clsid)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"CLSID\" + clsid.ToString("B"));
            if (key is null) return false;
            if (key.GetValue("AppID") is string { Length: > 0 }) return true;
            using var server = key.OpenSubKey("LocalServer32");
            return server is not null;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    /// <summary>A running preview: a child window of <paramref name="parent"/>
    /// with the handler drawing into it.</summary>
    internal sealed class Session : IDisposable
    {
        private nint _handler;
        private nint _window;

        private Session(nint handler, nint window)
        {
            _handler = handler;
            _window = window;
        }

        /// <summary>Starts the preview, or returns why it couldn't.</summary>
        public static (Session? Session, string? Problem) Start(string path, nint parent, RECT bounds, uint background, uint text)
        {
            if (Handler(path) is not { } clsid) return (null, "Windows has no isolated preview for this file type.");
            var window = CreateWindowExW(0, "STATIC", null, WsChild | WsVisible | WsClipChildren | WsClipSiblings,
                bounds.Left, bounds.Top, Math.Max(1, bounds.Right - bounds.Left), Math.Max(1, bounds.Bottom - bounds.Top), parent, 0, 0, 0);
            if (window == 0) return (null, "The preview window couldn't be created.");
            SetWindowPos(window, 0, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
            nint handler = 0;
            var iid = PreviewHandlerId;
            if (CoCreateInstance(&clsid, 0, ClsctxLocalServer, &iid, &handler) < 0 || handler == 0)
            {
                DestroyWindow(window);
                return (null, "The preview couldn't be started.");
            }
            var session = new Session(handler, window);
            if (!Initialize(handler, path))
            {
                session.Dispose();
                return (null, "This preview doesn't accept a read-only copy of the file.");
            }
            session.Theme(background, text);
            var local = new RECT { Right = bounds.Right - bounds.Left, Bottom = bounds.Bottom - bounds.Top };
            // IPreviewHandler::SetWindow(HWND, const RECT*), DoPreview()
            if (((delegate* unmanaged[Stdcall]<nint, nint, RECT*, int>)Slot(handler, 3))(handler, window, &local) < 0
                || ((delegate* unmanaged[Stdcall]<nint, int>)Slot(handler, 5))(handler) < 0)
            {
                session.Dispose();
                return (null, "Windows couldn't preview this file.");
            }
            // Explorer sizes again after DoPreview; some handlers (the font
            // previewer) lay out only then.
            _ = ((delegate* unmanaged[Stdcall]<nint, RECT*, int>)Slot(handler, 4))(handler, &local);
            return (session, null);
        }

        /// <summary>Moves the preview to <paramref name="bounds"/> (client pixels of the parent).</summary>
        public void Move(RECT bounds)
        {
            if (_window == 0 || _handler == 0) return;
            var width = Math.Max(1, bounds.Right - bounds.Left);
            var height = Math.Max(1, bounds.Bottom - bounds.Top);
            MoveWindow(_window, bounds.Left, bounds.Top, width, height, true);
            var local = new RECT { Right = width, Bottom = height };
            // IPreviewHandler::SetRect
            _ = ((delegate* unmanaged[Stdcall]<nint, RECT*, int>)Slot(_handler, 4))(_handler, &local);
        }

        public void Show(bool visible)
        {
            if (_window != 0) ShowWindow(_window, visible ? 5 : 0);
        }

        /// <summary>IPreviewHandlerVisuals, when offered: the app's colors.</summary>
        private void Theme(uint background, uint text)
        {
            var iid = VisualsId;
            nint visuals = 0;
            if (Marshal.QueryInterface(_handler, in iid, out visuals) < 0 || visuals == 0) return;
            try
            {
                _ = ((delegate* unmanaged[Stdcall]<nint, uint, int>)Slot(visuals, 3))(visuals, background);
                _ = ((delegate* unmanaged[Stdcall]<nint, uint, int>)Slot(visuals, 5))(visuals, text);
            }
            finally
            {
                Marshal.Release(visuals);
            }
        }

        public void Dispose()
        {
            if (_handler != 0)
            {
                // IPreviewHandler::Unload
                _ = ((delegate* unmanaged[Stdcall]<nint, int>)Slot(_handler, 6))(_handler);
                Marshal.Release(_handler);
                _handler = 0;
            }
            if (_window != 0)
            {
                DestroyWindow(_window);
                _window = 0;
            }
        }
    }

    /// <summary>Hands the file over read-only: a stream first (the handler never
    /// learns the path), then the path, then a shell item.</summary>
    private static bool Initialize(nint handler, string path)
    {
        var iid = InitializeWithStreamId;
        if (Marshal.QueryInterface(handler, in iid, out var target) >= 0 && target != 0)
        {
            try
            {
                if (SHCreateStreamOnFileEx(path, StgmRead | StgmShareDenyWrite, 0x80, 0, 0, out var stream) >= 0 && stream != 0)
                {
                    try
                    {
                        if (((delegate* unmanaged[Stdcall]<nint, nint, uint, int>)Slot(target, 3))(target, stream, StgmRead) >= 0) return true;
                    }
                    finally
                    {
                        Marshal.Release(stream);
                    }
                }
            }
            finally
            {
                Marshal.Release(target);
            }
        }
        iid = InitializeWithFileId;
        if (Marshal.QueryInterface(handler, in iid, out target) >= 0 && target != 0)
        {
            try
            {
                fixed (char* file = path)
                {
                    if (((delegate* unmanaged[Stdcall]<nint, char*, uint, int>)Slot(target, 3))(target, file, StgmRead) >= 0) return true;
                }
            }
            finally
            {
                Marshal.Release(target);
            }
        }
        iid = InitializeWithItemId;
        if (Marshal.QueryInterface(handler, in iid, out target) >= 0 && target != 0)
        {
            try
            {
                var itemId = ShellItemId;
                if (SHCreateItemFromParsingName(path, 0, &itemId, out var item) >= 0 && item != 0)
                {
                    try
                    {
                        if (((delegate* unmanaged[Stdcall]<nint, nint, uint, int>)Slot(target, 3))(target, item, StgmRead) >= 0) return true;
                    }
                    finally
                    {
                        Marshal.Release(item);
                    }
                }
            }
            finally
            {
                Marshal.Release(target);
            }
        }
        return false;
    }

    private static nint Slot(nint instance, int index) => (*(nint**)instance)[index];

    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private const uint WsChild = 0x40000000;
    private const uint WsVisible = 0x10000000;
    private const uint WsClipChildren = 0x02000000;
    private const uint WsClipSiblings = 0x04000000;
    private const uint SwpNoSize = 0x1;
    private const uint SwpNoMove = 0x2;
    private const uint SwpNoActivate = 0x10;

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, nint* instance);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int AssocQueryStringW(int flags, int kind, string association, string? extra, char* output, ref uint size);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateStreamOnFileEx(string file, uint mode, uint attributes, int create, nint template, out nint stream);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, nint bindContext, Guid* riid, out nint item);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string? windowName, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool DestroyWindow(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool MoveWindow(nint window, int x, int y, int width, int height, bool repaint);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool ShowWindow(nint window, int command);
}

/// <summary>
/// The preview handler inside the document preview window: a placeholder
/// that the handler's child window tracks, with a status line and the
/// "Open externally" fallback when the preview can't start.
/// </summary>
internal sealed partial class ShellPreviewHost : UserControl
{
    private readonly string _path;
    private readonly Border _placeholder = new() { Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private readonly TextBlock _status = LinkUi.Caption("Loading the Windows preview…");
    private ShellPreview.Session? _session;
    private bool _started;

    public ShellPreviewHost(string path)
    {
        _path = path;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_placeholder, "Windows preview of " + Path.GetFileName(path));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_status, "Windows preview status");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(_status, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(new Border { Child = _status, Padding = new Thickness(12, 4, 12, 4) });
        Grid.SetRow(_placeholder, 1);
        layout.Children.Add(_placeholder);
        Content = layout;
        _placeholder.SizeChanged += (_, _) => Place();
        Loaded += (_, _) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Start);
        Unloaded += (_, _) =>
        {
            _session?.Dispose();
            _session = null;
        };
    }

    /// <summary>The window that owns the preview's child window.</summary>
    public Window? Owner { get; set; }

    private void Start()
    {
        if (_started || Owner is null || XamlRoot is null) return;
        _started = true;
        var parent = WinRT.Interop.WindowNative.GetWindowHandle(Owner);
        var dark = ActualTheme == ElementTheme.Dark;
        var background = dark ? 0x202020u : 0xF3F3F3u;
        var text = dark ? 0xFFFFFFu : 0x000000u;
        var (session, problem) = ShellPreview.Session.Start(_path, parent, Bounds(), background, text);
        if (session is null)
        {
            _status.Text = (problem ?? "Windows couldn't preview this file.") + " Use Open externally instead.";
            return;
        }
        _session = session;
        _status.Text = "Preview by Windows, running outside Zerus. The file is read-only here.";
        Place();
    }

    private void Place()
    {
        if (_session is null || XamlRoot is null) return;
        _session.Move(Bounds());
    }

    /// <summary>The placeholder in the owner's client pixels.</summary>
    private ShellPreview.RECT Bounds()
    {
        var scale = XamlRoot?.RasterizationScale ?? 1;
        var origin = _placeholder.TransformToVisual(null).TransformPoint(default);
        return new ShellPreview.RECT
        {
            Left = (int)Math.Round(origin.X * scale),
            Top = (int)Math.Round(origin.Y * scale),
            Right = (int)Math.Round((origin.X + _placeholder.ActualWidth) * scale),
            Bottom = (int)Math.Round((origin.Y + _placeholder.ActualHeight) * scale),
        };
    }
}
