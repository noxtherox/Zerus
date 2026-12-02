using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Zerus.App.Models;

/// <summary>
/// "Open .md files with Zerus" (Settings › General): registers this copy of
/// the app for <c>.md</c> and <c>.markdown</c> under
/// <c>HKEY_CURRENT_USER\Software\Classes</c> (no administrator rights), so it
/// appears in File Explorer's "Open with" list. Windows only lets the user
/// pick the default app, so the setting then opens Default apps. Nothing
/// outside the Zerus ProgID and its OpenWithProgids entries is changed.
/// <para>
/// UI tests must not touch the real keys: under automation the classes root
/// is <c>ZERUS_TEST_REGISTRY_ROOT</c> (a scratch path below
/// <c>HKCU\Software\ZerusTest\</c>), and registration is refused without it.
/// </para>
/// </summary>
internal static class FileAssociation
{
    public const string ProgId = "Zerus.WinUI.Markdown";
    public static readonly string[] Extensions = [".md", ".markdown"];

    /// <summary>The classes root below HKCU, or null when writing is not allowed.</summary>
    public static string? ClassesRoot => App.Automation
        ? Environment.GetEnvironmentVariable("ZERUS_TEST_REGISTRY_ROOT") is { Length: > 0 } scratch
            && scratch.StartsWith(@"Software\ZerusTest\", StringComparison.OrdinalIgnoreCase) ? scratch : null
        : @"Software\Classes";

    private static string Executable => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Zerus.exe");

    public static string Command(string executable) => $"\"{executable}\" \"%1\"";

    public enum State { NotRegistered, Registered, OtherCopy, Unavailable }

    public static State Current()
    {
        if (ClassesRoot is not { } root) return State.Unavailable;
        try
        {
            using var command = Registry.CurrentUser.OpenSubKey($@"{root}\{ProgId}\shell\open\command");
            if (command?.GetValue(null) is not string value) return State.NotRegistered;
            return string.Equals(value, Command(Executable), StringComparison.OrdinalIgnoreCase) ? State.Registered : State.OtherCopy;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return State.Unavailable;
        }
    }

    /// <summary>Registers this executable as a handler for Markdown files.</summary>
    public static void Register()
    {
        var root = ClassesRoot ?? throw new InvalidOperationException("File associations aren't written during UI tests.");
        var executable = Executable;
        using (var progId = Registry.CurrentUser.CreateSubKey($@"{root}\{ProgId}"))
        {
            progId.SetValue(null, "Markdown document");
            progId.SetValue("FriendlyTypeName", "Markdown document");
            using (var icon = progId.CreateSubKey("DefaultIcon")) icon.SetValue(null, $"\"{executable}\",0");
            using (var open = progId.CreateSubKey(@"shell\open"))
            {
                open.SetValue("FriendlyAppName", "Zerus");
                using var command = open.CreateSubKey("command");
                command.SetValue(null, Command(executable));
            }
            using var application = progId.CreateSubKey("Application");
            application.SetValue("ApplicationName", "Zerus");
            application.SetValue("ApplicationIcon", $"\"{executable}\",0");
        }
        foreach (var extension in Extensions)
        {
            using var list = Registry.CurrentUser.CreateSubKey($@"{root}\{extension}\OpenWithProgids");
            list.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.None);
        }
        RegisterApplication(root, executable);
        Notify();
    }

    /// <summary><c>Applications\&lt;exe&gt;</c>: lists Zerus under "Open with ›
    /// Choose another app" for any document, which opens it in the Files hub.
    /// An entry that another program (or another copy) owns is left alone.</summary>
    private static void RegisterApplication(string root, string executable)
    {
        var key = $@"{root}\Applications\{Path.GetFileName(executable)}";
        using (var existing = Registry.CurrentUser.OpenSubKey(key + @"\shell\open\command"))
        {
            if (existing?.GetValue(null) is string value && !string.Equals(value, Command(executable), StringComparison.OrdinalIgnoreCase)) return;
        }
        using var application = Registry.CurrentUser.CreateSubKey(key);
        application.SetValue("FriendlyAppName", "Zerus");
        using var command = application.CreateSubKey(@"shell\open\command");
        command.SetValue(null, Command(executable));
    }

    /// <summary>Removes only what <see cref="Register"/> added.</summary>
    public static void Unregister()
    {
        var root = ClassesRoot ?? throw new InvalidOperationException("File associations aren't written during UI tests.");
        Registry.CurrentUser.DeleteSubKeyTree($@"{root}\{ProgId}", throwOnMissingSubKey: false);
        foreach (var extension in Extensions)
        {
            using var list = Registry.CurrentUser.OpenSubKey($@"{root}\{extension}\OpenWithProgids", writable: true);
            list?.DeleteValue(ProgId, throwOnMissingValue: false);
        }
        var application = $@"{root}\Applications\{Path.GetFileName(Executable)}";
        bool ours;
        using (var command = Registry.CurrentUser.OpenSubKey(application + @"\shell\open\command"))
        {
            ours = command?.GetValue(null) is string value && string.Equals(value, Command(Executable), StringComparison.OrdinalIgnoreCase);
        }
        if (ours) Registry.CurrentUser.DeleteSubKeyTree(application, throwOnMissingSubKey: false);
        Notify();
    }

    /// <summary>Opens Settings › Apps › Default apps, where Windows lets the user choose.</summary>
    public static void OpenDefaultApps()
    {
        if (App.Automation) return;
        _ = Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:defaultapps"));
    }

    private static void Notify()
    {
        if (ClassesRoot == @"Software\Classes")
        {
            // SHCNE_ASSOCCHANGED, SHCNF_IDLIST: Explorer refreshes its association cache.
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        }
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
