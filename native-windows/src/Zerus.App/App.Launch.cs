using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace Zerus.App;

/// <summary>
/// Opening files and folders from Explorer or the command line (macOS
/// <c>MacDesktopFileOpen</c>), with one running instance: a second launch
/// hands its arguments to the running app (Windows App SDK
/// <c>AppInstance</c> redirection, which works unpackaged) and exits.
/// <list type="bullet">
/// <item>A folder opens as a vault (an existing window on it is brought forward).</item>
/// <item>A Markdown file inside a vault that a window shows opens there; inside
/// another vault (a folder with <c>.zerus/</c>, or one the CLI knows) a window
/// opens on that vault; anywhere else it opens as an external note.</item>
/// </list>
/// UI tests stay multi-instance unless they set <c>ZERUS_SINGLE_INSTANCE_KEY</c>.
/// </summary>
public partial class App
{
    private static DispatcherQueue? _dispatcher;

    private static string? InstanceKey => !Automation
        ? "Zerus.WinUI"
        : Environment.GetEnvironmentVariable("ZERUS_SINGLE_INSTANCE_KEY") is { Length: > 0 } key ? "Zerus.WinUI.Test." + key : null;

    /// <summary>True when another instance took this launch; this process then exits.</summary>
    private static async Task<bool> RedirectToRunningInstanceAsync()
    {
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        if (InstanceKey is not { } key) return false;
        try
        {
            var instance = AppInstance.FindOrRegisterForKey(key);
            if (!instance.IsCurrent)
            {
                await instance.RedirectActivationToAsync(AppInstance.GetCurrent().GetActivatedEventArgs());
                return true;
            }
            instance.Activated += (_, args) =>
            {
                var paths = args.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launch
                    ? LaunchPaths(SplitCommandLine(launch.Arguments ?? string.Empty))
                    : [];
                _dispatcher?.TryEnqueue(DispatcherQueuePriority.Normal, () => OpenPaths(paths, bringForward: true));
            };
        }
        catch (Exception error)
        {
            // Without instancing every launch simply opens its own window.
            Log(error);
        }
        return false;
    }

    /// <summary>The existing files and folders among command-line arguments
    /// (the executable itself and switches are skipped).</summary>
    internal static List<string> LaunchPaths(IEnumerable<string> arguments)
    {
        var self = Environment.ProcessPath;
        var result = new List<string>();
        foreach (var argument in arguments)
        {
            if (argument.Length == 0 || argument.StartsWith('-')) continue;
            string full;
            try
            {
                full = Path.GetFullPath(argument);
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }
            if (string.Equals(full, self, StringComparison.OrdinalIgnoreCase) || full.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
            if ((Directory.Exists(full) || File.Exists(full)) && !result.Contains(full, StringComparer.OrdinalIgnoreCase)) result.Add(full);
        }
        return result;
    }

    /// <summary>Windows command-line splitting (CommandLineToArgvW rules for
    /// quotes and backslashes).</summary>
    internal static List<string> SplitCommandLine(string line)
    {
        var result = new List<string>();
        var current = new System.Text.StringBuilder();
        var quoted = false;
        var any = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '\\')
            {
                var slashes = 0;
                while (i < line.Length && line[i] == '\\')
                {
                    slashes++;
                    i++;
                }
                if (i < line.Length && line[i] == '"')
                {
                    current.Append('\\', slashes / 2);
                    if (slashes % 2 == 1)
                    {
                        current.Append('"');
                    }
                    else
                    {
                        quoted = !quoted;
                    }
                }
                else
                {
                    current.Append('\\', slashes);
                    i--;
                }
                any = true;
            }
            else if (c == '"')
            {
                quoted = !quoted;
                any = true;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (any) result.Add(current.ToString());
                current.Clear();
                any = false;
            }
            else
            {
                current.Append(c);
                any = true;
            }
        }
        if (any) result.Add(current.ToString());
        return result;
    }

    /// <summary>The vault a file belongs to: the nearest folder with
    /// <c>.zerus/</c>, else a vault known to the CLI or opened before that contains it.</summary>
    internal static string? VaultRootFor(string file)
    {
        for (var directory = Path.GetDirectoryName(file); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            if (Directory.Exists(Path.Combine(directory, ".zerus"))) return directory;
        }
        var candidates = Models.AppSettings.KnownVaults().Select(vault => vault.Path).ToList();
        if (Models.AppSettings.Current.LastVaultPath is { } last) candidates.Add(last);
        return candidates
            .Where(root => Contains(root, file))
            .OrderByDescending(root => root.Length)
            .FirstOrDefault();
    }

    internal static bool Contains(string root, string path)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(root), path);
        return relative != "." && !relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
    }

    private static MainWindow CreateWindow(string? vaultPath)
    {
        var window = new MainWindow(vaultPath)
        {
            RequestedRoot = vaultPath is not null && Directory.Exists(vaultPath) ? Path.GetFullPath(vaultPath) : Models.AppSettings.Current.StartupVault(),
        };
        OpenWindows.Add(window);
        window.Closed += (_, _) => OpenWindows.Remove(window);
        if (Automation) window.AppWindow.Show(activateWindow: false);
        else window.Activate();
        return window;
    }

    /// <summary>First launch: the first folder argument (or the vault of the
    /// first file) opens in the first window; the other paths follow.</summary>
    private void LaunchFirstWindow()
    {
        var paths = LaunchPaths(Environment.GetCommandLineArgs().Skip(1));
        var vault = paths.FirstOrDefault(Directory.Exists) ?? paths.Where(File.Exists).Select(VaultRootFor).FirstOrDefault(root => root is not null);
        _window = CreateWindow(vault);
        OpenPaths(paths.Where(path => path != vault).ToList(), bringForward: false);
    }

    /// <summary>Opens launch paths in this instance: at startup, or forwarded
    /// from a second launch.</summary>
    internal static void OpenPaths(IReadOnlyList<string> paths, bool bringForward)
    {
        var windows = OpenWindows.OfType<MainWindow>().ToList();
        if (paths.Count == 0)
        {
            if (bringForward && windows.FirstOrDefault() is { } first) Forward(first);
            else if (windows.Count == 0) CreateWindow(null);
            return;
        }
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                var existing = windows.FirstOrDefault(window => window.VaultRoot is { } root && string.Equals(Path.GetFullPath(root), path, StringComparison.OrdinalIgnoreCase));
                if (existing is not null) Forward(existing);
                else windows.Add(CreateWindow(path));
                continue;
            }
            var target = windows.FirstOrDefault(window => window.VaultRoot is { } root && Contains(root, path));
            if (target is null && VaultRootFor(path) is { } vault)
            {
                target = CreateWindow(vault);
            }
            target ??= windows.FirstOrDefault(window => window.VaultRoot is not null) ?? windows.FirstOrDefault() ?? CreateWindow(null);
            if (!windows.Contains(target)) windows.Add(target);
            target.OpenDesktopFile(path);
            if (bringForward) Forward(target);
        }
    }

    private static void Forward(Window window)
    {
        if (Automation) window.AppWindow.Show(activateWindow: false);
        else window.Activate();
    }
}
