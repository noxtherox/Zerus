using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json.Serialization;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Zerus.App.Models;

/// <summary>
/// Recently opened vaults and their icons on this PC (macOS
/// <c>MacRecentVaults</c>): <c>recent-vaults.json</c> in the device store,
/// images in <c>VaultIcons\</c>. Never written into a vault. Icon values:
/// null (first letter), <c>letter:AB</c>, <c>emoji:😀</c>, <c>tabler:Name</c>,
/// <c>image:file.png</c>.
/// </summary>
internal static class RecentVaults
{
    /// <summary>MacWorkspace keeps the 12 most recent vaults.</summary>
    private const int Limit = 12;
    private static RecentVaultsState? _state;

    /// <summary>Raised after the list or an icon changes (any window).</summary>
    public static event EventHandler? Changed;

    private static string? FilePath => DeviceStore.PathFor("recent-vaults.json");

    public static string? ImageFolder => DeviceStore.PathFor("VaultIcons");

    private static RecentVaultsState State => _state ??= DeviceStore.Read(FilePath, RecentVaultsJsonContext.Default.RecentVaultsState) ?? new RecentVaultsState();

    private static void Save()
    {
        DeviceStore.Write(FilePath, State, RecentVaultsJsonContext.Default.RecentVaultsState);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Scratch folders (test fixtures, previews) never belong in the recent list.</summary>
    public static bool IsTemporary(string path)
    {
        if (App.Automation) return false;
        var temporary = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        var candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return candidate.Equals(temporary, StringComparison.OrdinalIgnoreCase)
            || candidate.StartsWith(temporary + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Recent vaults, most recent first. Like the Mac, a folder
    /// that is missing (moved, renamed or on a disconnected drive) stays
    /// listed so it can be reconnected; see <see cref="Available"/>.</summary>
    public static List<string> Stored() => State.Recents.Where(path => !IsTemporary(path)).Take(Limit).ToList();

    /// <summary>Whether the recent vault's folder is reachable now.</summary>
    public static bool Available(string path)
    {
        try
        {
            return Directory.Exists(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>"Reconnect this vault…": the folder chosen for a missing
    /// recent vault replaces it and keeps its icon. The chosen vault was just
    /// opened, so it stays the most recent.</summary>
    public static void Reconnect(string missing, string replacement)
    {
        var icon = Zerus.Core.RecentVaultList.Forget(State.Recents, State.Icons, missing);
        Zerus.Core.RecentVaultList.Touch(State.Recents, replacement, Limit);
        if (icon is not null && !State.Icons.ContainsKey(Zerus.Core.RecentVaultList.IconKey(replacement)))
        {
            State.Icons[Zerus.Core.RecentVaultList.IconKey(replacement)] = icon;
        }
        else
        {
            DeleteImage(icon, null);
        }
        Save();
    }

    /// <summary>Moves <paramref name="path"/> to the front when a vault opens.</summary>
    public static void Touch(string path)
    {
        if (IsTemporary(path)) return;
        Zerus.Core.RecentVaultList.Touch(State.Recents, path, Limit);
        Save();
    }

    /// <summary>Hides a vault from the recent list (and drops its icon). The
    /// folder and its notes are untouched.</summary>
    public static void Forget(string path)
    {
        DeleteImage(Zerus.Core.RecentVaultList.Forget(State.Recents, State.Icons, path), null);
        Save();
    }

    public static string? Icon(string path) => State.Icons.GetValueOrDefault(Zerus.Core.RecentVaultList.IconKey(path));

    public static void SetIcon(string path, string? value)
    {
        var key = Zerus.Core.RecentVaultList.IconKey(path);
        DeleteImage(State.Icons.GetValueOrDefault(key), value);
        if (value is null) State.Icons.Remove(key);
        else State.Icons[key] = value;
        Save();
    }

    private static void DeleteImage(string? old, string? replacement)
    {
        if (old is null || !old.StartsWith("image:", StringComparison.Ordinal) || old == replacement || ImageFolder is not { } folder) return;
        try
        {
            File.Delete(Path.Combine(folder, old[6..]));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Stores <paramref name="source"/> as a 160 px square PNG
    /// (aspect fill, centred) and uses it as the vault's icon.</summary>
    public static async Task SetImageAsync(string path, string source)
    {
        if (ImageFolder is not { } folder) throw new IOException("Vault icons can't be stored during UI tests without ZERUS_DEVICE_DIR.");
        const uint side = 160;
        byte[] png;
        using (var input = await Windows.Storage.Streams.FileRandomAccessStream.OpenAsync(source, Windows.Storage.FileAccessMode.Read))
        {
            BitmapDecoder decoder;
            try
            {
                decoder = await BitmapDecoder.CreateAsync(input);
            }
            catch (Exception error) when (error is COMException or ArgumentException)
            {
                throw new IOException("That file could not be read as an image.", error);
            }
            var (width, height) = (decoder.OrientedPixelWidth, decoder.OrientedPixelHeight);
            if (width == 0 || height == 0) throw new IOException("That file could not be read as an image.");
            var scale = Math.Max((double)side / width, (double)side / height);
            var scaledWidth = Math.Max(side, (uint)Math.Ceiling(width * scale));
            var scaledHeight = Math.Max(side, (uint)Math.Ceiling(height * scale));
            var transform = new BitmapTransform
            {
                ScaledWidth = scaledWidth,
                ScaledHeight = scaledHeight,
                InterpolationMode = BitmapInterpolationMode.Fant,
                Bounds = new BitmapBounds { X = (scaledWidth - side) / 2, Y = (scaledHeight - side) / 2, Width = side, Height = side },
            };
            var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
            using var output = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, side, side, 96, 96, pixels.DetachPixelData());
            await encoder.FlushAsync();
            png = new byte[output.Size];
            output.Seek(0);
            await output.ReadAsync(png.AsBuffer(), (uint)png.Length, InputStreamOptions.None);
        }
        Directory.CreateDirectory(folder);
        var file = DeviceStore.VaultKey(path) + "-" + Guid.NewGuid().ToString("N")[..8] + ".png";
        await File.WriteAllBytesAsync(Path.Combine(folder, file), png);
        SetIcon(path, "image:" + file);
    }

    public static string Name(string path) => Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } name ? name : path;

    /// <summary>The parent folder, abbreviated, so same-named vaults stay distinguishable.</summary>
    public static string Location(string path)
    {
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) ?? path;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (parent.Equals(home, StringComparison.OrdinalIgnoreCase)) return "~";
        if (parent.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return "~" + parent[home.Length..];
        return parent;
    }

    public static string Letter(string path) =>
        Name(path).FirstOrDefault(char.IsLetterOrDigit) is var c and not '\0' ? char.ToUpperInvariant(c).ToString() : "V";

    /// <summary>Menu label: the folder name, plus its location when another
    /// recent vault shares the same name.</summary>
    public static string MenuTitle(string path, IReadOnlyList<string> paths) =>
        paths.Any(other => !other.Equals(path, StringComparison.OrdinalIgnoreCase) && Name(other).Equals(Name(path), StringComparison.OrdinalIgnoreCase))
            ? Name(path) + " — " + Location(path)
            : Name(path);

    /// <summary>The tile colour (macOS system pink, indigo, teal, orange,
    /// green, purple, blue, red, mint, brown), seeded by the path.</summary>
    public static Windows.UI.Color Tint(string path)
    {
        uint[] palette = [0xFF2D55, 0x5856D6, 0x30B0C7, 0xFF9500, 0x28CD41, 0xAF52DE, 0x007AFF, 0xFF3B30, 0x00C7BE, 0xA2845E];
        var seed = 5381UL;
        foreach (var b in System.Text.Encoding.UTF8.GetBytes(path)) seed = unchecked(seed * 33 + b);
        var rgb = palette[(int)(seed % (ulong)palette.Length)];
        return Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }
}

internal sealed class RecentVaultsState
{
    public List<string> Recents { get; set; } = [];

    /// <summary>Upper-cased vault path → icon value.</summary>
    public Dictionary<string, string> Icons { get; set; } = [];
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(RecentVaultsState))]
internal sealed partial class RecentVaultsJsonContext : JsonSerializerContext;
