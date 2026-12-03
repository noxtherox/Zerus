using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace Zerus.App.Links;

/// <summary>
/// Downloads from Full HTML previews (macOS <c>MacHTMLDownloads</c>): a
/// download is accepted only from <c>blob:</c>/<c>data:</c> or a reviewed
/// origin, at most 16 run at once and one destination prompt is open at a
/// time. The user picks every destination ("Save download from HTML
/// preview"); WebView2 writes a partial file that becomes the destination
/// only when the transfer finishes. The "HTML downloads" window lists active
/// transfers (progress, Cancel) and the last 30 finished ones (Show in File
/// Explorer). A preview's web view stays alive after the preview closes
/// until its accepted downloads finish.
/// </summary>
internal static class HtmlDownloads
{
    public const int MaximumActive = 16;
    private const int MaximumRecent = 30;

    internal sealed class Entry
    {
        public required string Name { get; set; }
        public string Status { get; set; } = "Choose destination";
        public string? Path { get; set; }
        public double Progress { get; set; } = -1;
        public CoreWebView2DownloadOperation? Operation { get; set; }
        public CoreWebView2? Owner { get; init; }
        /// <summary>The window whose preview started the download (closing it ends the transfer).</summary>
        public Microsoft.UI.WindowId? Window { get; set; }
        public bool Saved { get; set; }
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static readonly List<Entry> Active = [];
    private static readonly List<Entry> Recent = [];
    private static bool _choosing;
    private static Window? _window;
    private static StackPanel? _list;
    private static readonly Dictionary<CoreWebView2, Action> PendingClose = new(ReferenceEqualityComparer.Instance);

    public static int ActiveCount => Active.Count;

    /// <summary>Handles downloads for one preview's web view.</summary>
    /// <param name="allowed">Whether the preview allows a download from this address now.</param>
    /// <param name="owner">The preview's window (for the save picker).</param>
    /// <param name="report">Shows a message in the preview.</param>
    public static void Attach(CoreWebView2 core, Func<string, bool> allowed, Func<Microsoft.UI.WindowId?> owner, Action<string> report)
    {
        // The preview profile's own default folder: WebView2 reserves a file there while the
        // destination prompt is open, so nothing is ever left in the user's Downloads folder.
        var staging = System.IO.Path.Combine(LinkUi.DeviceDirectory, "Preview", "Downloads");
        try
        {
            Directory.CreateDirectory(staging);
            core.Profile.DefaultDownloadFolderPath = staging;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            App.Log(error);
        }
        core.DownloadStarting += async (_, args) =>
        {
            args.Handled = true; // No WebView2 download bubble: the panel shows transfers.
            var uri = args.DownloadOperation.Uri;
            if (!allowed(uri))
            {
                args.Cancel = true;
                report("This download isn't from the preview's reviewed origins, so it was blocked.");
                return;
            }
            if (_choosing || Active.Count >= MaximumActive)
            {
                args.Cancel = true;
                report("Choose the current download destination, or finish/cancel an active transfer before starting another HTML download.");
                return;
            }
            var deferral = args.GetDeferral();
            var entry = new Entry { Name = SuggestedName(args.ResultFilePath), Owner = core };
            Active.Add(entry);
            Changed();
            _choosing = true;
            try
            {
                var window = owner();
                entry.Window = window;
                var extension = System.IO.Path.GetExtension(entry.Name);
                var path = window is { } id
                    ? await LinkUi.PickSaveFileAsync(id, System.IO.Path.GetFileNameWithoutExtension(entry.Name), "Download", extension.Length > 0 ? extension : ".bin")
                    : null;
                if (path is null || !Active.Contains(entry)) // Canceled, or its window closed meanwhile.
                {
                    args.Cancel = true;
                    if (Active.Contains(entry)) Finish(entry, "Canceled");
                    return;
                }
                entry.Status = "Preparing destination…";
                entry.Path = path;
                args.ResultFilePath = path;
                entry.Operation = args.DownloadOperation;
                entry.Status = "Downloading…";
                Track(entry, report);
                Show();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException)
            {
                args.Cancel = true;
                Finish(entry, error.Message);
                report(error.Message);
            }
            finally
            {
                _choosing = false;
                deferral.Complete();
                Changed();
            }
        };
    }

    /// <summary>Closes a preview's web view now, or once its downloads finish.</summary>
    public static void CloseWhenIdle(CoreWebView2? core, Action close)
    {
        if (core is null || !Active.Exists(entry => ReferenceEquals(entry.Owner, core)))
        {
            close();
            return;
        }
        PendingClose[core] = close;
    }

    /// <summary>Whether closing this window would end active downloads: all of
    /// them when the app quits (the last main window closes), otherwise the
    /// ones its previews started.</summary>
    public static bool Blocks(Microsoft.UI.WindowId window, bool quitting) => Pending(window, quitting).Count > 0;

    private static List<Entry> Pending(Microsoft.UI.WindowId window, bool quitting) =>
        Active.Where(entry => quitting || entry.Window == window).ToList();

    /// <summary>The quit warning (MacHTMLDownloads.prepareToQuit): Keep downloading,
    /// or cancel the incomplete transfers and continue closing.</summary>
    public static async Task<bool> ConfirmCloseAsync(XamlRoot root, Microsoft.UI.WindowId window, bool quitting)
    {
        if (!Blocks(window, quitting)) return true;
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "HTML downloads are still active",
            Content = new TextBlock
            {
                Text = quitting
                    ? "Keep Zerus open to finish them, or quit and cancel incomplete transfers. Existing destination files stay unchanged until a transfer completes."
                    : "Keep this window open to finish them, or close it and cancel incomplete transfers. Existing destination files stay unchanged until a transfer completes.",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = quitting ? "Quit and cancel downloads" : "Close and cancel downloads",
            CloseButtonText = "Keep downloading",
            DefaultButton = ContentDialogButton.Close,
        };
        try
        {
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return false;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return false; // Another dialog is open in this window.
        }
        // Cancel and wait (MacHTMLTransfer.cancelAndWait) so no partial transfer outlives the window.
        var stopping = new List<Task>();
        foreach (var entry in Pending(window, quitting))
        {
            if (entry.Operation is { } operation)
            {
                stopping.Add(entry.Done.Task);
                operation.Cancel();
            }
            else Finish(entry, "Canceled");
        }
        await Task.WhenAny(Task.WhenAll(stopping), Task.Delay(TimeSpan.FromSeconds(3)));
        if (quitting) _window?.Close();
        return true;
    }

    private static void Track(Entry entry, Action<string> report)
    {
        var operation = entry.Operation!;
        var last = DateTime.MinValue;
        operation.BytesReceivedChanged += (_, _) =>
        {
            if (DateTime.UtcNow - last < TimeSpan.FromMilliseconds(500)) return;
            last = DateTime.UtcNow;
            entry.Progress = operation.TotalBytesToReceive is { } total && total > 0 ? (double)operation.BytesReceived / total : -1;
            Changed();
        };
        operation.StateChanged += (_, _) =>
        {
            switch (operation.State)
            {
                case CoreWebView2DownloadState.Completed:
                    entry.Saved = true;
                    Finish(entry, "Saved");
                    break;
                case CoreWebView2DownloadState.Interrupted:
                    var reason = operation.InterruptReason == CoreWebView2DownloadInterruptReason.UserCanceled ? "Canceled" : "Download failed: " + Reason(operation.InterruptReason);
                    Finish(entry, reason);
                    if (reason != "Canceled") report(entry.Name + ": " + reason);
                    break;
            }
        };
    }

    private static string Reason(CoreWebView2DownloadInterruptReason reason) => reason switch
    {
        CoreWebView2DownloadInterruptReason.FileAccessDenied => "access to the destination was denied.",
        CoreWebView2DownloadInterruptReason.FileNoSpace => "the disk is full.",
        CoreWebView2DownloadInterruptReason.NetworkFailed or CoreWebView2DownloadInterruptReason.NetworkDisconnected or CoreWebView2DownloadInterruptReason.NetworkTimeout => "the network connection failed.",
        CoreWebView2DownloadInterruptReason.ServerFailed or CoreWebView2DownloadInterruptReason.ServerBadContent or CoreWebView2DownloadInterruptReason.ServerNoRange => "the server failed.",
        _ => reason.ToString() + ".",
    };

    private static void Finish(Entry entry, string status)
    {
        entry.Status = status;
        entry.Operation = null;
        entry.Done.TrySetResult();
        Active.Remove(entry);
        Recent.Insert(0, entry);
        if (Recent.Count > MaximumRecent) Recent.RemoveRange(MaximumRecent, Recent.Count - MaximumRecent);
        if (entry.Owner is { } core && !Active.Exists(other => ReferenceEquals(other.Owner, core)) && PendingClose.Remove(core, out var close))
        {
            close();
        }
        Changed();
    }

    /// <summary>The last path component, without characters Windows rejects; "Download" when empty.</summary>
    internal static string SuggestedName(string? path)
    {
        var name = System.IO.Path.GetFileName(path ?? string.Empty);
        foreach (var invalid in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(invalid, '-');
        name = name.Trim().TrimEnd('.');
        return name.Length == 0 ? "Download" : name;
    }

    /// <summary>Opens (or brings forward) the "HTML downloads" window.</summary>
    public static void Show()
    {
        if (_window is not null)
        {
            if (App.Automation) _window.AppWindow.Show(activateWindow: false);
            else _window.Activate();
            Changed();
            return;
        }
        var window = new Window { Title = "HTML downloads" };
        window.SystemBackdrop = new Microsoft.UI.Xaml.Media.MicaBackdrop();
        window.AppWindow.Resize(new Windows.Graphics.SizeInt32(620, 430));
        _list = new StackPanel { Spacing = 8 };
        var layout = new StackPanel { Spacing = 10, Padding = new Thickness(20) };
        layout.Children.Add(new TextBlock { Text = "HTML downloads", Style = LinkUi.Style("SubtitleTextBlockStyle") });
        layout.Children.Add(LinkUi.Caption("Accepted downloads continue when you leave a preview. Files are saved only after the transfer finishes."));
        layout.Children.Add(new ScrollViewer { Content = _list, MaxHeight = 320 });
        window.Content = layout;
        window.Closed += (_, _) =>
        {
            _window = null;
            _list = null;
        };
        _window = window;
        InterfaceScale.Track(window);
        if (App.Automation) window.AppWindow.Show(activateWindow: false);
        else window.Activate();
        Changed();
    }

    private static void Changed()
    {
        if (_list is null) return;
        _list.Children.Clear();
        if (Active.Count == 0 && Recent.Count == 0)
        {
            _list.Children.Add(LinkUi.Caption("No HTML downloads"));
            return;
        }
        foreach (var entry in Active.Concat(Recent))
        {
            var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(6), Background = LinkUi.Brush("CardBackgroundFillColorDefaultBrush") };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(new TextBlock { Text = entry.Name, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(LinkUi.Caption(entry.Status));
            if (Active.Contains(entry) && entry.Operation is not null)
            {
                text.Children.Add(new ProgressBar { IsIndeterminate = entry.Progress < 0, Value = Math.Max(0, entry.Progress) * 100, Maximum = 100 });
            }
            row.Children.Add(text);
            Button? action = null;
            if (Active.Contains(entry))
            {
                var operation = entry.Operation;
                action = LinkUi.Button("Cancel", () => operation?.Cancel());
                action.IsEnabled = operation is not null;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(action, "Cancel " + entry.Name);
            }
            else if (entry.Saved && entry.Path is { } saved)
            {
                action = LinkUi.Button("Show in File Explorer", () => LinkUi.ShowInExplorer(saved));
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(action, "Show " + entry.Name + " in File Explorer");
            }
            if (action is not null)
            {
                action.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(action, 1);
                row.Children.Add(action);
            }
            _list.Children.Add(row);
        }
    }
}
