using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace Zerus.App.Editor;

/// <summary>
/// Remote (http/https) image previews (<c>MacRemoteImageStore</c>). In-memory
/// only: the original address stays in the Markdown and nothing downloaded is
/// written to the vault or disk. Requests send no cookies, credentials or
/// cache, accept <c>image/*</c>, time out after 15 s per request and 30 s in
/// total, and stop at 50 MB. Responses are kept for their Cache-Control
/// max-age (60 s by default, at most 300 s; never with no-store/no-cache),
/// up to 64 images and 64 MB of pixels. A failed address is not retried until
/// the note reloads or Retry is chosen.
/// </summary>
internal static partial class RemoteImages
{
    private const long MaxBytes = 50L * 1024 * 1024;
    private const int MaxEntries = 64;
    private const long MaxCost = 64L * 1024 * 1024;

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        UseCookies = false,
        Credentials = null,
        PreAuthenticate = false,
        UseProxy = true,
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 5,
    })
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    private sealed record Cached(NoteImage Image, byte[] Bytes, DateTimeOffset Expires, long Cost);

    private static readonly Dictionary<string, Cached> Cache = new(StringComparer.Ordinal);
    private static readonly HashSet<string> Failures = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Task<NoteImage?>> Loading = new(StringComparer.Ordinal);

    /// <summary>True for an absolute http or https address.</summary>
    public static bool IsRemote(string reference) =>
        Uri.TryCreate(reference, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    /// <summary>Cached raw image bytes for standalone image copy, or null.</summary>
    public static byte[]? CachedBytes(string reference) =>
        Cache.TryGetValue(reference, out var hit) && hit.Expires > DateTimeOffset.UtcNow ? hit.Bytes : null;

    /// <summary>Forgets a cached image or failure (the Retry action).</summary>
    public static void Forget(string reference)
    {
        Cache.Remove(reference);
        Failures.Remove(reference);
    }

    /// <summary>The preview, or null when unavailable. Runs on the UI thread
    /// (BitmapImage decoding); the download happens on the thread pool.</summary>
    public static Task<NoteImage?> LoadAsync(string reference)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var expired in Cache.Where(pair => pair.Value.Expires <= now).Select(pair => pair.Key).ToList()) Cache.Remove(expired);
        if (Cache.TryGetValue(reference, out var hit)) return Task.FromResult<NoteImage?>(hit.Image);
        if (Failures.Contains(reference)) return Task.FromResult<NoteImage?>(null);
        if (Loading.TryGetValue(reference, out var running)) return running;
        var task = FetchAsync(reference);
        Loading[reference] = task;
        _ = task.ContinueWith(_ => Loading.Remove(reference), TaskScheduler.FromCurrentSynchronizationContext());
        return task;
    }

    private static async Task<NoteImage?> FetchAsync(string reference)
    {
        if (!Uri.TryCreate(reference, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            Failures.Add(reference);
            return null;
        }
        try
        {
            var (bytes, lifetime) = await Task.Run(() => DownloadAsync(uri)).ConfigureAwait(true);
            if (bytes is null)
            {
                Failures.Add(reference);
                return null;
            }
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            if (bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0 || bitmap.PixelWidth > 16_384 || bitmap.PixelHeight > 16_384
                || (long)bitmap.PixelWidth * bitmap.PixelHeight > 40_000_000)
            {
                Failures.Add(reference);
                return null;
            }
            var image = new NoteImage(bitmap, bitmap.PixelWidth, bitmap.PixelHeight);
            var cost = 4L * bitmap.PixelWidth * bitmap.PixelHeight;
            if (lifetime > TimeSpan.Zero && cost <= MaxCost)
            {
                while (Cache.Count > 0 && (Cache.Count >= MaxEntries || Cache.Values.Sum(item => item.Cost) + cost > MaxCost))
                {
                    Cache.Remove(Cache.MinBy(pair => pair.Value.Expires).Key);
                }
                Cache[reference] = new Cached(image, bytes, DateTimeOffset.UtcNow + lifetime, cost);
            }
            return image;
        }
        catch (Exception error) when (error is COMException or IOException or ArgumentException)
        {
            Failures.Add(reference);
            return null;
        }
    }

    private static async Task<(byte[]? Bytes, TimeSpan Lifetime)> DownloadAsync(Uri uri)
    {
        using var overall = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Accept.ParseAdd("image/*");
            request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, overall.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.RequestMessage?.RequestUri?.Scheme is not ("http" or "https")) return (null, TimeSpan.Zero);
            if (response.Content.Headers.ContentLength is > MaxBytes) return (null, TimeSpan.Zero);
            await using var body = await response.Content.ReadAsStreamAsync(overall.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[16_384];
            int read;
            while ((read = await body.ReadAsync(chunk, overall.Token).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaxBytes) return (null, TimeSpan.Zero);
                buffer.Write(chunk, 0, read);
            }
            return (buffer.ToArray(), Lifetime(response.Headers.CacheControl?.ToString()));
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or OperationCanceledException or IOException)
        {
            return (null, TimeSpan.Zero);
        }
    }

    /// <summary>How long a response may be reused (MacRemoteImageStore).</summary>
    internal static TimeSpan Lifetime(string? cacheControl)
    {
        var control = (cacheControl ?? string.Empty).ToLowerInvariant();
        if (control.Contains("no-store", StringComparison.Ordinal) || control.Contains("no-cache", StringComparison.Ordinal)) return TimeSpan.Zero;
        var seconds = 60.0;
        if (MaxAge().Match(control) is { Success: true } match && double.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            seconds = Math.Min(300, value);
        }
        return TimeSpan.FromSeconds(seconds);
    }

    [GeneratedRegex(@"max-age\s*=\s*([0-9]+)")]
    private static partial Regex MaxAge();
}
