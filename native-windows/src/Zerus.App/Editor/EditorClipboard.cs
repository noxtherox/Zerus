using Zerus.Core;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>Downloads the web images of pasted HTML (NativeHTMLImageDownload):
/// http(s) only, no cookies or credentials, 15 s per image, 60 s in total,
/// four at a time, within the 50 MB left after the Markdown and embedded
/// images (NativeHTMLImageBudget). Any image that can't be loaded refuses the
/// paste with the Mac's message (a <see cref="NoteOperationException"/>).</summary>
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
        var budget = HtmlClipboard.DownloadBudget(paste);
        var remote = paste.Images.Where(image => image.Bytes is null && image.Url is not null).ToList();
        if (remote.Count == 0) return result;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel, deadline.Token);
        using var gate = new SemaphoreSlim(4);
        NoteOperationException? failure = null;
        void Fail(string message)
        {
            Interlocked.CompareExchange(ref failure, new NoteOperationException(message), null);
            stop.Cancel();
        }
        async Task FetchAsync(HtmlImage image)
        {
            try
            {
                await gate.WaitAsync(stop.Token).ConfigureAwait(false);
                try
                {
                    using var response = await Http.GetAsync(image.Url, HttpCompletionOption.ResponseHeadersRead, stop.Token).ConfigureAwait(false);
                    if (response.RequestMessage?.RequestUri is not { Scheme: "http" or "https" } final || final.UserInfo.Length > 0)
                    {
                        Fail(HtmlClipboard.ImageRedirected);
                        return;
                    }
                    if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > ClipboardFragment.Limit)
                    {
                        Fail(HtmlClipboard.ImageDownloadFailed);
                        return;
                    }
                    await using var stream = await response.Content.ReadAsStreamAsync(stop.Token).ConfigureAwait(false);
                    using var buffer = new MemoryStream();
                    var chunk = new byte[81920];
                    int read;
                    while ((read = await stream.ReadAsync(chunk, stop.Token).ConfigureAwait(false)) > 0)
                    {
                        if (Interlocked.Add(ref budget, -read) < 0)
                        {
                            Fail(HtmlClipboard.ImagesTooLarge);
                            return;
                        }
                        buffer.Write(chunk, 0, read);
                    }
                    lock (result) result[image.Reference] = buffer.ToArray();
                }
                finally
                {
                    gate.Release();
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                // Esc, the 60 s limit or another image's failure.
            }
            catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
            {
                // A refused connection, or this image's own 15 s timeout.
                Fail(HtmlClipboard.ImageDownloadFailed);
            }
        }
        await Task.WhenAll(remote.Select(FetchAsync)).ConfigureAwait(true);
        cancel.ThrowIfCancellationRequested();
        if (failure is not null) throw failure;
        if (deadline.IsCancellationRequested) throw new NoteOperationException(HtmlClipboard.ImagesTooSlow);
        return result;
    }
}
