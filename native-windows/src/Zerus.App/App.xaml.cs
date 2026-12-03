using Microsoft.UI.Xaml;

namespace Zerus.App;

public partial class App : Application
{
    private Window? _window;

    /// <summary>Every main window (Ctrl+Shift+N opens more, as on macOS).</summary>
    internal static List<Window> OpenWindows { get; } = [];

    /// <summary>Opens another workspace window on a vault.</summary>
    internal static void NewWindow(string? vaultPath)
    {
        var window = new MainWindow(vaultPath);
        OpenWindows.Add(window);
        window.Closed += (_, _) => OpenWindows.Remove(window);
        if (Automation) window.AppWindow.Show(activateWindow: false);
        else window.Activate();
    }

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, args) => Log(args.Exception);
        Models.AppSettings.Changed += (_, _) => InterfaceScale.ApplyText();
    }

    /// <summary>Appends to %TEMP%\Zerus-WinUI.log; diagnostics only.</summary>
    internal static void Log(Exception error)
    {
        try
        {
            File.AppendAllText(
                Path.Combine(Path.GetTempPath(), "Zerus-WinUI.log"),
                $"{DateTimeOffset.Now:O} {error}{Environment.NewLine}");
        }
        catch (IOException)
        {
        }
    }

    /// <summary>Set by UI tests (<c>ZERUS_AUTOMATION=1</c>): the window opens
    /// behind other windows without taking keyboard focus, and per-device
    /// settings are not written.</summary>
    internal static bool Automation { get; } = Environment.GetEnvironmentVariable("ZERUS_AUTOMATION") == "1";

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        // A second launch hands its files to the running app (App.Launch.cs).
        if (await RedirectToRunningInstanceAsync())
        {
            Exit();
            return;
        }
        // `Zerus.exe <folder>` opens that vault instead of the remembered one;
        // `Zerus.exe <file.md>` opens the note (Explorer's "Open with").
        // Interface text size overrides application resources before any window loads.
        InterfaceScale.ApplyText();
        // History cleanups and automatic retention keep images this PC's recovery drafts name.
        Zerus.Core.History.HistoryMaintenance.DraftFolders = MainWindow.HistoryDraftFolders;
        LaunchFirstWindow();
    }
}
