using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zerus.Core;

namespace Zerus.App;

/// <summary>
/// "Recover your vault" (native-ios VaultRecoveryScreen): an interrupted
/// change conflicts with an outside edit, so each affected file shows its
/// Current, Original and Intended versions and a Keep choice (Keep current by
/// default). Apply choices asks for confirmation, then saves every version in
/// a recovery copy before writing the chosen ones (<see cref="VaultRecovery"/>).
/// Refresh review re-reads the files; Not now leaves the files untouched.
/// </summary>
internal static class VaultRecoveryDialog
{
    /// <summary>Shows the review until the choices are applied (returning
    /// the recovery copy's path) or it is dismissed (null). Further
    /// conflicts found by a refresh are reviewed in the same loop.</summary>
    public static async Task<string?> ShowAsync(XamlRoot xamlRoot, string root, VaultRecoveryReview review, IReadOnlyList<VaultRecoveryDraft>? drafts = null)
    {
        var choices = review.Files.ToDictionary(file => file.Path, _ => VaultRecoveryChoice.Current, StringComparer.Ordinal);
        string? error = null;
        while (true)
        {
            var action = await ReviewAsync(xamlRoot, review, choices, error, drafts);
            error = null;
            if (action == ContentDialogResult.None) return null;
            if (action == ContentDialogResult.Secondary)
            {
                // Refresh review: a newer state needs a new review; none means it finished.
                try
                {
                    await Task.Run(() => FolderOperations.Recover(root));
                    return string.Empty;
                }
                catch (VaultRecoveryRequiredException refreshed)
                {
                    review = refreshed.Review;
                    choices = review.Files.ToDictionary(file => file.Path, file => choices.GetValueOrDefault(file.Path), StringComparer.Ordinal);
                }
                catch (Exception failure) when (failure is NoteOperationException or IOException or UnauthorizedAccessException)
                {
                    error = failure.Message;
                }
                continue;
            }
            if (!await ConfirmAsync(xamlRoot, VaultRecovery.ChangedCount(review, choices))) continue;
            try
            {
                var current = review;
                var chosen = new Dictionary<string, VaultRecoveryChoice>(choices, StringComparer.Ordinal);
                return await Task.Run(() => VaultRecovery.Resolve(root, current, chosen, drafts));
            }
            catch (Exception failure) when (failure is NoteOperationException or IOException or UnauthorizedAccessException)
            {
                error = failure.Message;
            }
        }
    }

    private static async Task<ContentDialogResult> ReviewAsync(XamlRoot xamlRoot, VaultRecoveryReview review, Dictionary<string, VaultRecoveryChoice> choices, string? error, IReadOnlyList<VaultRecoveryDraft>? drafts)
    {
        var panel = new StackPanel { Spacing = 10, MaxWidth = 560 };
        panel.Children.Add(new TextBlock { Text = "An interrupted change needs a decision", Style = Style("BodyStrongTextBlockStyle"), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(Caption("Another app or device changed a file before Zerus could finish recovering. Compare the saved versions, then choose what to keep for each file."));
        panel.Children.Add(new TextBlock { Text = "Every version will be saved in a recovery copy before your choices are applied.", TextWrapping = TextWrapping.Wrap });
        if (error is not null)
        {
            var issue = new TextBlock { Text = error, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Foreground = Brush("SystemFillColorCautionBrush") };
            AutomationProperties.SetAutomationId(issue, "RecoveryError");
            panel.Children.Add(issue);
        }
        if (drafts is { Count: > 0 })
        {
            // Unsaved editor text (VaultRecoveryScreen "Unsaved drafts").
            var unsaved = new StackPanel { Spacing = 4, Padding = new Thickness(12, 10, 12, 10), CornerRadius = new CornerRadius(6), Background = Brush("CardBackgroundFillColorDefaultBrush") };
            unsaved.Children.Add(new TextBlock { Text = "Unsaved drafts", Style = Style("BodyStrongTextBlockStyle") });
            foreach (var draft in drafts) unsaved.Children.Add(Version(draft.Path, draft.Data, "Unsaved draft"));
            unsaved.Children.Add(Caption("These drafts will also be kept in the recovery copy. They will not replace your choices below."));
            panel.Children.Add(unsaved);
        }
        foreach (var file in review.Files)
        {
            var section = new StackPanel { Spacing = 4, Padding = new Thickness(12, 10, 12, 10), CornerRadius = new CornerRadius(6), Background = Brush("CardBackgroundFillColorDefaultBrush") };
            section.Children.Add(new TextBlock { Text = file.Path, Style = Style("BodyStrongTextBlockStyle"), IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap });
            section.Children.Add(Version("Current", file.Current, "On disk when reviewed"));
            section.Children.Add(Version("Original", file.Original, "Before the interrupted change"));
            section.Children.Add(Version("Intended", file.Intended, "The interrupted change’s result"));
            var keep = new ComboBox { Header = "Keep", MinWidth = 200 };
            AutomationProperties.SetName(keep, "Keep " + file.Path);
            foreach (var choice in new[] { VaultRecoveryChoice.Current, VaultRecoveryChoice.Original, VaultRecoveryChoice.Intended })
            {
                keep.Items.Add(new ComboBoxItem { Content = VaultRecovery.Label(choice), Tag = choice.ToString() });
            }
            keep.SelectedIndex = (int)choices[file.Path];
            var path = file.Path;
            keep.SelectionChanged += (_, _) => { if (keep.SelectedIndex >= 0) choices[path] = (VaultRecoveryChoice)keep.SelectedIndex; };
            section.Children.Add(keep);
            if (file.OutsideChange) section.Children.Add(Caption("The current file contains an outside change."));
            panel.Children.Add(section);
        }
        panel.Children.Add(Caption("No choices are applied until you confirm. A file that changes again will need a refreshed review."));
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Recover your vault",
            Content = new ScrollViewer { Content = panel, MaxHeight = 560 },
            PrimaryButtonText = "Apply choices",
            SecondaryButtonText = "Refresh review",
            CloseButtonText = "Not now",
            DefaultButton = ContentDialogButton.Primary,
        };
        return await dialog.ShowAsync();
    }

    /// <summary>One saved version (RecoveryFileVersions): its size or "No
    /// file", with the text (or a note for binary data) when expanded.</summary>
    internal static Expander Version(string name, byte[]? data, string explanation)
    {
        var header = new StackPanel { Spacing = 1 };
        header.Children.Add(new TextBlock { Text = name + " · " + (data is null ? "No file" : VaultRecovery.Size(data.LongLength)) });
        header.Children.Add(new TextBlock { Text = explanation, Style = Style("CaptionTextBlockStyle"), Opacity = 0.7 });
        FrameworkElement body;
        if (data is null)
        {
            body = Caption("No file in this version. Choosing this version removes the file. The other versions stay in the recovery copy.");
        }
        else if (VaultRecovery.TextPreview(data) is { } text)
        {
            var preview = new StackPanel { Spacing = 4 };
            preview.Children.Add(new TextBlock { Text = text, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12 });
            if (data.Length > 256 * 1024) preview.Children.Add(Caption("Showing the beginning of this version. The full file is kept in the recovery copy."));
            body = new ScrollViewer { Content = preview, MaxHeight = 200 };
        }
        else
        {
            body = Caption("File version · " + VaultRecovery.Size(data.LongLength));
        }
        var expander = new Expander { Header = header, Content = body, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(expander, name + " version");
        return expander;
    }

    private static async Task<bool> ConfirmAsync(XamlRoot xamlRoot, int changed)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Apply recovery choices?",
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = changed == 0
                    ? "The current files will stay as they are. Every saved version will be retained in Settings → Recovery copies."
                    : $"{changed} {(changed == 1 ? "file will" : "files will")} change to the versions you selected, including any selected deletions. Every saved version will be retained in Settings → Recovery copies.",
            },
            PrimaryButtonText = "Save choices and reopen",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    internal static TextBlock Caption(string text) => new() { Text = text, Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap, Opacity = 0.8 };

    private static Style Style(string key) => (Style)Application.Current.Resources[key];

    private static Brush Brush(string key) => global::Zerus.App.Editor.BlockRow.Brush(key);
}
