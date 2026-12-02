using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zerus.App.Models;
using Zerus.Core;
using Zerus.Core.Cleanup;

namespace Zerus.App;

/// <summary>
/// The Images manager (macOS MacImagesView): images in the open note
/// (remove with review → <c>.trash/assets</c>), recently deleted images
/// (restore, optionally re-attached; delete permanently) and undo of the
/// last removal, through Zerus.Core.Cleanup.ImageLifecycle.
/// </summary>
internal sealed partial class ImagesWindow : Window
{
    private readonly string _root;
    private readonly string _notePath;
    private readonly Func<Task> _changed;
    private readonly StackPanel _panel = new() { Spacing = 8, Padding = new Thickness(20) };
    private ImagePlan? _lastRemoval;

    public ImagesWindow(string root, string notePath, Func<Task> changed)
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
        Header("In this note");
        var body = snapshot.NoteBody(_notePath) ?? string.Empty;
        var images = InlineImages.Occurrences(body);
        if (images.Count == 0) Muted("No images in this note.");
        foreach (var image in images)
        {
            var remove = new Button { Content = "Remove…", IsEnabled = image.Exact };
            ToolTipService.SetToolTip(remove, image.Exact ? "Move the image to Recently deleted" : "This image's Markdown can't be edited safely on Windows.");
            remove.Click += async (_, _) => await ReviewAsync(() => ImageLifecycle.PrepareRemove(_root, snapshot, _notePath, image), remember: true);
            Row(image.Caption.Length > 0 ? image.Caption : "Image", image.Reference, remove);
        }
        if (_lastRemoval is { } last)
        {
            var undo = new Button { Content = "Undo last removal" };
            undo.Click += async (_, _) => await ReviewAsync(() => ImageLifecycle.PrepareUndo(_root, last), remember: false, clearUndo: true);
            _panel.Children.Add(undo);
        }

        Header("Recently deleted");
        if (snapshot.Index.Entries.Count == 0) Muted("No deleted images.");
        foreach (var entry in snapshot.Index.Entries.OrderByDescending(entry => entry.DeletedAt, StringComparer.Ordinal))
        {
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var restore = new Button { Content = "Restore" };
            restore.Click += async (_, _) => await ReviewAsync(() => ImageLifecycle.PrepareRestore(_root, snapshot, entry.Id, reattach: entry.Markdown is not null), remember: false);
            var purge = new Button { Content = "Delete permanently" };
            purge.Click += async (_, _) => await ReviewAsync(() => ImageLifecycle.PreparePurge(_root, snapshot, (string[])[entry.Id]), remember: false);
            actions.Children.Add(restore);
            actions.Children.Add(purge);
            Row(entry.Name, $"{entry.OriginalPath} · deleted {entry.DeletedAt}", actions);
        }

        await AddVaultImagesAsync(snapshot);
    }

    /// <summary>Shows the plan's review, then applies it.</summary>
    private async Task ReviewAsync(Func<ImagePlan> prepare, bool remember, bool clearUndo = false)
    {
        if (Content is not FrameworkElement root) return;
        ImagePlan plan;
        try
        {
            plan = await Task.Run(prepare);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or VaultException)
        {
            Muted(error.Message);
            return;
        }
        var confirm = new ContentDialog
        {
            XamlRoot = root.XamlRoot,
            Title = plan.Title,
            Content = new TextBlock { Text = plan.Explanation + (plan.Files.Count > 0 ? "\n\n" + string.Join("\n", plan.Files) : string.Empty), TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = plan.Kind switch { ImageChangeKind.Purge => "Delete permanently", ImageChangeKind.Restore => "Restore", ImageChangeKind.Undo => "Undo", _ when plan.NotesChanged.Count == 0 => "Move to Recently deleted", _ => "Remove" },
            CloseButtonText = "Cancel",
            DefaultButton = plan.Kind == ImageChangeKind.Purge ? ContentDialogButton.Close : ContentDialogButton.Primary,
            RequestedTheme = root.ActualTheme,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        try
        {
            await Task.Run(() => ImageLifecycle.Apply(_root, plan));
            if (remember) _lastRemoval = plan;
            if (clearUndo) _lastRemoval = null;
            await _changed();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or VaultException or EditException)
        {
            Muted(error.Message);
            return;
        }
        await RefreshAsync();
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
