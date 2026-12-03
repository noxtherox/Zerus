using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.Core;
using Zerus.Core.Cleanup;

namespace Zerus.App;

/// <summary>
/// Images manager › In this vault: every visible image file with the notes
/// that show it; unused files (nothing refers to them, including history and
/// recovery data) can move to Recently deleted after a review.
/// </summary>
internal sealed partial class ImagesWindow
{
    private int _vaultGeneration;

    private async Task AddVaultImagesAsync(ImageSnapshot snapshot)
    {
        var generation = ++_vaultGeneration;
        Header("In this vault");
        var loading = new TextBlock { Text = "Checking vault images…", Opacity = 0.7 };
        _panel.Children.Add(loading);
        IReadOnlyList<VaultImage> images;
        try
        {
            var root = _root;
            images = await Task.Run(() => ImageLifecycle.VaultImages(root, snapshot));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or VaultException)
        {
            if (generation == _vaultGeneration) loading.Text = "Vault images are unavailable: " + error.Message;
            return;
        }
        if (generation != _vaultGeneration || !_panel.Children.Contains(loading)) return;
        _panel.Children.Remove(loading);
        var unused = images.Where(image => !image.Used).Select(image => image.Path).ToList();
        var summary = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        summary.Children.Add(new TextBlock
        {
            Text = $"{images.Count} image file{(images.Count == 1 ? "" : "s")} · {unused.Count} unused",
            Opacity = 0.7,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (unused.Count > 1)
        {
            var all = new Button { Content = $"Move {unused.Count} unused to Recently deleted…" };
            all.Click += async (_, _) => await ReviewAsync(fresh => ImageLifecycle.PrepareTrashUnused(_root, fresh, unused), remember: true);
            summary.Children.Add(all);
        }
        _panel.Children.Add(summary);
        if (images.Count == 0) Muted("No image files outside hidden folders.");
        foreach (var image in images)
        {
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var reveal = new Button { Content = "Show in File Explorer" };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(reveal, "Show " + image.Path + " in File Explorer");
            var full = Path.Combine(_root, image.Path.Replace('/', Path.DirectorySeparatorChar));
            reveal.Click += (_, _) => System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{full}\"")?.Dispose();
            actions.Children.Add(reveal);
            if (!image.Used)
            {
                var move = new Button { Content = "Move to Recently deleted…" };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(move, "Move " + image.Path + " to Recently deleted");
                var path = image.Path;
                move.Click += async (_, _) => await ReviewAsync(fresh => ImageLifecycle.PrepareTrashUnused(_root, fresh, (string[])[path]), remember: true);
                actions.Children.Add(move);
            }
            var use = image.Notes.Count switch
            {
                0 when image.Used => "kept by history or other data",
                0 => "unused",
                1 => "in " + image.Notes[0],
                _ => $"in {image.Notes.Count} notes: " + string.Join(", ", image.Notes),
            };
            Row(image.Name, $"{image.Path} · {Size(image.Size)} · {use}", actions);
        }
    }

    private static string Size(long bytes) => bytes switch
    {
        < 1024 => bytes.ToString(CultureInfo.CurrentCulture) + " B",
        < 1024 * 1024 => (bytes / 1024.0).ToString("0.#", CultureInfo.CurrentCulture) + " KB",
        _ => (bytes / (1024.0 * 1024)).ToString("0.#", CultureInfo.CurrentCulture) + " MB",
    };
}
