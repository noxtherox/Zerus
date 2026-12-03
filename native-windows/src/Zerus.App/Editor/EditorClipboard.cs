using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>Downloads the web images of pasted HTML (NativeHTMLImageDownload):
/// http(s) only, no cookies or credentials, 15 s per image, 60 s and 50 MB in
/// total, four at a time. Failed images are simply missing from the result.</summary>
internal static class EditorClipboard
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        UseCookies = false,
        Credentials = null,
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 5,
    })
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    public static async Task<Dictionary<string, byte[]>> FetchImagesAsync(HtmlPaste paste, CancellationToken cancel = default)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var remote = paste.Images.Where(image => image.Bytes is null && image.Url is { Scheme: "http" or "https" }).ToList();
        if (remote.Count == 0) return result;
        using var overall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        overall.CancelAfter(TimeSpan.FromSeconds(60));
        using var gate = new SemaphoreSlim(4);
        long budget = ClipboardFragment.Limit;
        var tasks = remote.Select(async image =>
        {
            try
            {
                await gate.WaitAsync(overall.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            try
            {
                using var response = await Http.GetAsync(image.Url, HttpCompletionOption.ResponseHeadersRead, overall.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode || response.RequestMessage?.RequestUri?.Scheme is not ("http" or "https")) return;
                if (response.Content.Headers.ContentLength is { } declared && declared > ClipboardFragment.Limit) return;
                var bytes = await response.Content.ReadAsByteArrayAsync(overall.Token).ConfigureAwait(false);
                if (Interlocked.Add(ref budget, -bytes.Length) < 0) return;
                lock (result) result[image.Reference] = bytes;
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException or OperationCanceledException or IOException)
            {
            }
            finally
            {
                gate.Release();
            }
        });
        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        return result;
    }
}
