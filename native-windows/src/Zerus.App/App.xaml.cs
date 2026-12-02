using Microsoft.UI.Xaml;

namespace Zerus.App;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, args) => Log(args.Exception);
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

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // `Zerus.exe <folder>` opens that vault instead of the remembered one.
        var arguments = Environment.GetCommandLineArgs();
        _window = new MainWindow(arguments.Length > 1 ? arguments[1] : null);
        _window.Activate();
    }
}
