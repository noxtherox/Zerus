using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zerus.App.Models;

namespace Zerus.App;

/// <summary>Import Desktop Settings review (MacDesktopSettingsImportView):
/// every value, palette, saved theme and vault preference is shown before
/// "Apply settings" changes anything.</summary>
internal sealed partial class SettingsWindow
{
    /// <summary>The last import's applied summary, shown on the General page.</summary>
    private static string? _importStatus;

    /// <summary>Shows the review; returns the applied summary, or null when cancelled.</summary>
    private static async Task<string?> ReviewImportAsync(XamlRoot root, string fileName, DesktopSettingsImport.Snapshot snapshot)
    {
        var destination = Vault?.Invoke();
        var content = new StackPanel { Spacing = 6 };
        content.Children.Add(new TextBlock { Text = fileName, Foreground = ThemeBrush("TextFillColorSecondaryBrush"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        content.Children.Add(new TextBlock { Text = "Apply these preferences on this PC. Current editor text and vault files are kept.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });

        if (DesktopSettingsImport.VaultReview(snapshot) is { } vaultItems)
        {
            if (destination is { } vault)
            {
                content.Children.Add(new TextBlock
                {
                    Text = "Vault preferences: " + (snapshot.VaultName ?? "Exported vault") + " → " + vault.Root,
                    Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                });
                foreach (var item in vaultItems) content.Children.Add(ReviewRow(item.Label, item.Value));
                var prefs = snapshot.Vault!;
                var missing = prefs.FolderOrder.Concat(prefs.KeptOpenFolders)
                    .Where(folder => !Directory.Exists(Path.Combine(vault.Root, folder.Replace('/', Path.DirectorySeparatorChar))))
                    .Distinct(StringComparer.Ordinal).ToList();
                if (missing.Count > 0) content.Children.Add(Caption("Absent folders are skipped for order and keep-open: " + string.Join(", ", missing)));
                content.Children.Add(Caption("Tabs, current filters and editor drafts are kept. The default folder may be created when you next make a note."));
            }
            else
            {
                content.Children.Add(Caption("This export has vault preferences for " + (snapshot.VaultName ?? "a vault") + ". Open the destination vault before importing vault settings; its new-note folder, folder order and kept-open folders will not be applied."));
            }
            content.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 6, 0, 6), Background = ThemeBrush("DividerStrokeColorDefaultBrush") });
        }

        foreach (var item in DesktopSettingsImport.Review(snapshot)) content.Children.Add(ReviewRow(item.Label, item.Value));
        content.Children.Add(PaletteRow("Light colours", snapshot.LightTheme));
        content.Children.Add(PaletteRow("Dark colours", snapshot.DarkTheme));
        content.Children.Add(ReviewRow("Saved themes", snapshot.SavedThemes.Count == 0 ? "None" : string.Join(", ", snapshot.SavedThemes.Select(theme => theme.Name))));
        foreach (var theme in snapshot.SavedThemes)
        {
            content.Children.Add(PaletteRow("    " + theme.Name + (ThemeLibrary.Exists(theme.Name) ? " (replaces saved theme)" : " (new)"), theme.Palette));
        }
        content.Children.Add(Caption("Matching saved theme names are replaced. Other saved themes are kept."));
        var issue = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Microsoft.UI.Colors.IndianRed), IsTextSelectionEnabled = true, Visibility = Visibility.Collapsed };
        content.Children.Add(issue);

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = WindowDark ? ElementTheme.Dark : ElementTheme.Light,
            Title = "Import desktop settings",
            Content = new ScrollViewer { Content = content, MaxHeight = 460, Padding = new Thickness(0, 0, 12, 0) },
            PrimaryButtonText = "Apply settings",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 640.0;
        string? applied = null;
        dialog.PrimaryButtonClick += (_, args) =>
        {
            try
            {
                applied = ApplyImport(snapshot, destination?.Root);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or Zerus.Core.NoteOperationException or Zerus.Core.EditException)
            {
                // Keep the review open and show why.
                args.Cancel = true;
                issue.Text = error.Message;
                issue.Visibility = Visibility.Visible;
            }
        };
        try
        {
            await dialog.ShowAsync();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return null;
        }
        return applied;
    }

    /// <summary>Applies a reviewed export: app preferences, then the open
    /// vault's new-note folder and sidebar preferences.</summary>
    private static string ApplyImport(DesktopSettingsImport.Snapshot snapshot, string? reviewedRoot)
    {
        // The review named a destination vault: never apply its vault
        // preferences to a different one (or while that vault is being switched).
        if (DesktopSettingsImport.VaultReview(snapshot) is not null)
        {
            var now = Vault?.Invoke()?.Root;
            if (!string.Equals(now, reviewedRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The open vault changed while this review was open (" + (reviewedRoot ?? "no vault") + " → " + (now ?? "no vault") + "). Nothing was applied; cancel and import again.");
            }
            if (reviewedRoot is not null && MainWindow.IsVaultBusy(reviewedRoot))
            {
                throw new InvalidOperationException("This vault's window is opening another vault or finishing an operation. Nothing was applied; wait until it has finished, then import again.");
            }
        }
        var result = DesktopSettingsImport.Apply(snapshot, Settings);
        var text = "Applied: " + string.Join(", ", result.Applied) + "." + (result.Skipped.Count > 0 ? " Not available here yet: " + string.Join(", ", result.Skipped) + "." : string.Empty);
        if (result.DefaultFolder is { } folder && Vault?.Invoke() is { } vault)
        {
            Zerus.Core.NoteOperations.SetDefaultNoteFolder(vault.Root, folder);
            text += $" New notes now go to {folder}.";
        }
        if (result.Vault is { } preferences)
        {
            text += Vault?.Invoke() is { } open
                ? " " + Sidebar.SidebarImport.Apply(open.Root, preferences)
                : " Open the destination vault before importing vault settings (folder order and kept-open folders were not applied).";
        }
        _importStatus = text;
        return text;
    }

    private static Grid ReviewRow(string label, string value)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
        var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Foreground = ThemeBrush("TextFillColorSecondaryBrush") };
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grid, label + ": " + value);
        return grid;
    }

    /// <summary>A palette's seven role colours as swatches, each named for UI Automation.</summary>
    private static Grid PaletteRow(string label, Dictionary<string, string> palette)
    {
        var swatches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (role, title) in ThemePresets.Roles)
        {
            if (ThemePresets.Color(palette, role) is not { } color) continue;
            var swatch = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(color), BorderThickness = new Thickness(1), BorderBrush = ThemeBrush("ControlStrokeColorDefaultBrush") };
            var description = title + ": " + palette.GetValueOrDefault(role, string.Empty);
            ToolTipService.SetToolTip(swatch, description);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(swatch, label.Trim() + " " + description);
            swatches.Children.Add(swatch);
        }
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(swatches, 1);
        grid.Children.Add(swatches);
        return grid;
    }
}
