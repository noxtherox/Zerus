using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zerus.App.Models;
using Zerus.Core;
using Zerus.Core.Cleanup;

namespace Zerus.App;

/// <summary>The last image removal (MacWorkspace.imageUndo): kept by the
/// main window for its vault, so Undo survives closing Images.</summary>
internal sealed class ImageUndoSlot
{
    public string? Root { get; set; }
    public ImagePlan? Plan { get; set; }
}

/// <summary>
/// The Images manager (macOS MacImagesView): images in the open note
/// (remove with review → <c>.trash/assets</c>), recently deleted images
/// (restore, optionally re-attached; delete permanently) and undo of the
/// last removal, through Zerus.Core.Cleanup.ImageLifecycle. Without a note
/// (Trash › Deleted Images…) it shows the vault's deleted images. Every
/// review saves the open note first and is refused while it keeps unsaved
/// text (MacWorkspace.imageSnapshot/applyImageChange), and is prepared
/// against the vault as saved now.
/// </summary>
internal sealed partial class ImagesWindow : Window
{
    private readonly string _root;
    private readonly string? _notePath;
    private readonly Func<Task<string?>> _changed;
    private readonly StackPanel _panel = new() { Spacing = 8, Padding = new Thickness(20) };

    /// <summary>Saves the open note; returns why a change can't be reviewed or applied now, or null.</summary>
    public Func<Task<string?>>? Ready { get; init; }

    /// <summary>Where the last removal is kept (the main window's slot).</summary>
    public ImageUndoSlot Undo { get; init; } = new();

    private ImagePlan? LastRemoval
    {
        get => Undo.Root == _root ? Undo.Plan : null;
        set
        {
            Undo.Root = _root;
            Undo.Plan = value;
        }
    }

    /// <summary>Marks the note's main window busy while a reviewed plan is
    /// applied, so it isn't closed meanwhile (MainWindow.WindowClose).</summary>
    public Func<IDisposable>? Busy { get; init; }
    // "Reattach restored images to their notes" (on by default, as on the Mac).
    private bool _reattach = true;

    /// <param name="changed">After a change: reloads the open note; returns a notice when its newer draft was kept instead.</param>
    public ImagesWindow(string root, string? notePath, Func<Task<string?>> changed)
    {
        _root = root;
        _notePath = notePath;
        _changed = changed;
        Title = "Images";
        SystemBackdrop = new MicaBackdrop();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Zerus.ico"));
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(720 * scale), (int)(680 * scale)));
        var scroller = new ScrollViewer { Content = _panel };
        scroller.RequestedTheme = AppSettings.Current.Appearance switch { "light" => ElementTheme.Light, "dark" => ElementTheme.Dark, _ => ElementTheme.Default };
        Content = scroller;
        InterfaceScale.Track(this);
        _ = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        _panel.Children.Clear();
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var refresh = new Button { Content = "Refresh" };
        refresh.Click += async (_, _) => await RefreshAsync();
        Grid.SetColumn(refresh, 1);
        top.Children.Add(refresh);
        _panel.Children.Add(top);
        ImageSnapshot snapshot;
        try
        {
            snapshot = await Task.Run(() => ImageLifecycle.Snapshot(_root));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or VaultException)
        {
            _panel.Children.Add(new TextBlock { Text = "Images are unavailable: " + error.Message, TextWrapping = TextWrapping.Wrap });
            return;
        }
        var images = _notePath is { } notePath ? InlineImages.Occurrences(snapshot.NoteBody(notePath) ?? string.Empty) : [];
        if (_notePath is not null)
        {
            Header("In this note");
            if (images.Count == 0) Muted("No images in this note.");
        }
        var occurrence = 0;
        foreach (var image in images)
        {
            var index = occurrence;
            occurrence++;
            var label = (image.Caption.Length > 0 ? image.Caption : "image") + ", occurrence " + occurrence.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var preview = new Button { Content = "Preview", IsEnabled = ImageLifecycle.CanPreview(image.Reference) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(preview, "Preview " + label);
            var reference = image.Reference;
            preview.Click += async (_, _) => await PreviewAsync(() => ImageLifecycle.PreviewBytes(_root, _notePath!, reference), image.Caption.Length > 0 ? image.Caption : "Image");
            var remove = new Button { Content = "Remove…", IsEnabled = image.Exact };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remove, "Remove " + label);
            ToolTipService.SetToolTip(remove, image.Exact ? "Move the image to Recently deleted" : "This image's Markdown can't be edited safely on Windows.");
            remove.Click += async (_, _) => await ReviewAsync(fresh =>
            {
                // MacImagesView.prepareRemoval: the occurrence is located again in the saved text.
                var saved = InlineImages.Occurrences(fresh.NoteBody(_notePath!) ?? string.Empty);
                if (index >= saved.Count || saved[index].Reference != image.Reference || saved[index].Caption != image.Caption)
                {
                    throw new NoteOperationException("The note changed. Review the image again.");
                }
                return ImageLifecycle.PrepareRemove(_root, fresh, _notePath!, saved[index]);
            }, remember: true);
            var noteActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            noteActions.Children.Add(preview);
            noteActions.Children.Add(remove);
            Row(image.Caption.Length > 0 ? image.Caption : "Image", image.Reference, noteActions);
        }
        if (LastRemoval is { } last)
        {
            var undo = new Button { Content = "Undo last removal" };
            undo.Click += async (_, _) => await ReviewAsync(_ => ImageLifecycle.PrepareUndo(_root, last), remember: false);
            _panel.Children.Add(undo);
        }

        Header("Recently deleted");
        if (snapshot.Index.Entries.Count == 0) Muted("No deleted images.");
        foreach (var entry in snapshot.Index.Entries.OrderByDescending(entry => entry.DeletedAt, StringComparer.Ordinal))
        {
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var preview = new Button { Content = "Preview" };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(preview, "Preview deleted " + entry.Name);
            var trashed = entry;
            preview.Click += async (_, _) => await PreviewAsync(() => ImageLifecycle.PreviewTrashed(_root, trashed), trashed.Name);
            var restore = new Button { Content = "Restore…" };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(restore, "Restore " + entry.Name);
            restore.Click += async (_, _) => await ReviewAsync(fresh => ImageLifecycle.PrepareRestore(_root, fresh, entry.Id, reattach: _reattach && entry.Markdown is not null), remember: false);
            var purge = new Button { Content = "Delete permanently…" };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(purge, "Delete " + entry.Name + " permanently");
            purge.Click += async (_, _) => await ReviewAsync(fresh => ImageLifecycle.PreparePurge(_root, fresh, (string[])[entry.Id]), remember: false);
            actions.Children.Add(preview);
            actions.Children.Add(restore);
            actions.Children.Add(purge);
            Row(entry.Name, $"{entry.OriginalLocation} · deleted {(entry.Date is { } date ? DateDisplay.DayTime(date) : entry.DeletedAt)}", actions);
        }
        if (snapshot.Index.Entries.Count > 0)
        {
            var reattach = new CheckBox { Content = "Reattach restored images to their notes", IsChecked = _reattach };
            reattach.Checked += (_, _) => _reattach = true;
            reattach.Unchecked += (_, _) => _reattach = false;
            _panel.Children.Add(reattach);
        }

        await AddVaultImagesAsync(snapshot);
    }

    /// <summary>Saves the open note, prepares the plan against the vault as
    /// saved now, shows its review, then applies it.</summary>
    private async Task ReviewAsync(Func<ImageSnapshot, ImagePlan> prepare, bool remember)
    {
        if (Content is not FrameworkElement root) return;
        if (Ready is not null && await Ready() is { } refusal)
        {
            Muted(refusal);
            return;
        }
        ImagePlan plan;
        try
        {
            var vault = _root;
            plan = await Task.Run(() => prepare(ImageLifecycle.Snapshot(vault)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or VaultException)
        {
            Muted(error.Message);
            return;
        }
        // MacImageReviewView: explanation, the notes and vault files it changes,
        // and for a permanent deletion an acknowledgement before the button enables.
        var body = new StackPanel { Spacing = 8, MaxWidth = 560 };
        body.Children.Add(new TextBlock { Text = plan.Explanation, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        if (plan.NotesChanged.Count > 0)
        {
            body.Children.Add(new TextBlock { Text = "Notes", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
            body.Children.Add(new TextBlock { Text = string.Join("\n", plan.NotesChanged), FontSize = 12, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        }
        if (plan.Files.Count > 0)
        {
            body.Children.Add(new TextBlock { Text = "Vault files", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
            body.Children.Add(new TextBlock { Text = string.Join("\n", plan.Files), FontSize = 12, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        }
        var confirm = new ContentDialog
        {
            XamlRoot = root.XamlRoot,
            Title = plan.Title,
            Content = new ScrollViewer { Content = body, MaxHeight = 420 },
            PrimaryButtonText = plan.Permanent ? "Delete permanently" : "Confirm",
            CloseButtonText = "Cancel",
            DefaultButton = plan.Permanent ? ContentDialogButton.Close : ContentDialogButton.Primary,
            RequestedTheme = root.ActualTheme,
        };
        if (plan.Permanent)
        {
            const string acknowledgement = "I understand these deleted image files cannot be recovered after deletion.";
            var understood = new CheckBox { Content = new TextBlock { Text = acknowledgement, TextWrapping = TextWrapping.Wrap } };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(understood, acknowledgement);
            body.Children.Add(understood);
            confirm.IsPrimaryButtonEnabled = false;
            understood.Checked += (_, _) => confirm.IsPrimaryButtonEnabled = true;
            understood.Unchecked += (_, _) => confirm.IsPrimaryButtonEnabled = false;
        }
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        // Typing during the review: save it first, or keep it and refuse.
        if (Ready is not null && await Ready() is { } late)
        {
            Muted(late);
            return;
        }
        using var busy = Busy?.Invoke();
        string? notice;
        try
        {
            await Task.Run(() => ImageLifecycle.Apply(_root, plan));
            // MacWorkspace.applyImageChange: a removal can be undone; any other change ends that.
            LastRemoval = remember ? plan : null;
            notice = await _changed();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or VaultException or EditException)
        {
            Muted(error.Message);
            return;
        }
        await RefreshAsync();
        if (notice is not null) Muted(notice);
    }

    /// <summary>Opens the image viewer on a local or deleted image (MacLeasedPreview).</summary>
    private async Task PreviewAsync(Func<byte[]> read, string title)
    {
        try
        {
            var bytes = await Task.Run(read);
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await stream.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(bytes));
            stream.Seek(0);
            var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            await bitmap.SetSourceAsync(stream);
            new ImageViewerWindow(new Editor.NoteImage(bitmap, bitmap.PixelWidth, bitmap.PixelHeight), title).Show();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or VaultException or System.Runtime.InteropServices.COMException)
        {
            Muted(error is System.Runtime.InteropServices.COMException ? "This image can't be previewed." : error.Message);
        }
    }

    private void Header(string text) => _panel.Children.Add(new TextBlock
    {
        Text = text,
        Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
        Margin = new Thickness(0, _panel.Children.Count == 0 ? 0 : 16, 0, 4),
    });

    private void Muted(string text) => _panel.Children.Add(new TextBlock { Text = text, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });

    private void Row(string title, string detail, FrameworkElement action)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = detail, FontSize = 12, Opacity = 0.65, TextTrimming = TextTrimming.CharacterEllipsis });
        grid.Children.Add(text);
        Grid.SetColumn(action, 1);
        action.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(action);
        _panel.Children.Add(grid);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
