using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using Zerus.Core;

namespace Zerus.App.Editor;

/// <summary>A decoded image preview (a bitmap, or an SVG drawn at its
/// natural size) and its size in pixels.</summary>
internal sealed record NoteImage(Microsoft.UI.Xaml.Media.ImageSource Bitmap, int PixelWidth, int PixelHeight);

/// <summary>
/// Loads vault images for inline previews. Bytes are read off the UI thread
/// (cloud placeholders may download first) with the same 50 MB limit and
/// 15 s deadline as the Apple apps, and decoded images are cached by path and
/// modification time so re-rendering a block does not flicker.
/// </summary>
internal static class NoteImages
{
    private const long MaxBytes = 50L * 1024 * 1024;
    private const int CacheSize = 64;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);
    private static readonly Dictionary<string, (DateTime Modified, NoteImage Image)> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<string> Recent = new();

    /// <summary>Returns null when the image is missing, too large, not
    /// decodable, or outside the vault.</summary>
    public static async Task<NoteImage?> LoadAsync(string reference, string notePath, string root)
    {
        if (RemoteImages.IsRemote(reference))
        {
            return await RemoteImages.LoadAsync(reference);
        }
        var path = VaultFiles.ResourceCandidates(reference, notePath, root).FirstOrDefault(File.Exists);
        return path is null ? null : await LoadFileAsync(path);
    }

    /// <summary>The preview for a session: an external note's local images
    /// resolve only through its project folder (MacExternalImages).</summary>
    public static async Task<NoteImage?> LoadAsync(string reference, NoteSession session)
    {
        if (!session.IsExternal || RemoteImages.IsRemote(reference))
        {
            return await LoadAsync(reference, session.RelativePath, session.Root);
        }
        return session.ExternalImagePath(reference) is { } path && File.Exists(path) ? await LoadFileAsync(path) : null;
    }

    private static async Task<NoteImage?> LoadFileAsync(string path)
    {
        try
        {
            var modified = File.GetLastWriteTimeUtc(path);
            if (Cache.TryGetValue(path, out var cached) && cached.Modified == modified)
            {
                Touch(path);
                return cached.Image;
            }
            using var timeout = new CancellationTokenSource(Deadline);
            var bytes = await Task.Run(async () =>
            {
                if (new FileInfo(path).Length > MaxBytes)
                {
                    return null;
                }
                return await File.ReadAllBytesAsync(path, timeout.Token).ConfigureAwait(false);
            }, timeout.Token);
            if (bytes is null)
            {
                return null;
            }
            var image = await DecodeAsync(bytes);
            if (image is null) return null;
            Cache[path] = (modified, image);
            Touch(path);
            while (Recent.Count > CacheSize)
            {
                Cache.Remove(Recent.Last!.Value);
                Recent.RemoveLast();
            }
            return image;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException or COMException)
        {
            return null;
        }
    }

    /// <summary>Decodes image bytes: SVG (MacImagePixels.decode; sized from its
    /// width/height or viewBox, within the image limits) or a bitmap. Null when
    /// it can't be decoded.</summary>
    internal static async Task<NoteImage?> DecodeAsync(byte[] bytes)
    {
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(bytes.AsBuffer());
        stream.Seek(0);
        if (Zerus.Core.Editing.SvgImage.IsSvg(bytes))
        {
            if (Zerus.Core.Editing.SvgImage.Size(bytes) is not var (width, height)) return null;
            var svg = new SvgImageSource { RasterizePixelWidth = width, RasterizePixelHeight = height };
            return await svg.SetSourceAsync(stream) == SvgImageSourceLoadStatus.Success
                ? new NoteImage(svg, (int)width, (int)height)
                : null;
        }
        var bitmap = new BitmapImage();
        await bitmap.SetSourceAsync(stream);
        return new NoteImage(bitmap, bitmap.PixelWidth, bitmap.PixelHeight);
    }

    private static void Touch(string path)
    {
        Recent.Remove(path);
        Recent.AddFirst(path);
    }
}
