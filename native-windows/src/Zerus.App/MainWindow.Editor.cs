using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Editor;
using Zerus.Core.Editing;

namespace Zerus.App;

/// <summary>
/// Editor chrome: the toolbar's attach/find buttons, focus mode (MacWorkspaceView
/// focusMode: hides the sidebar, note list and inspector), heading links
/// (<c>[[Note#Heading]]</c>), hover-preview lookups, and exporting the text
/// kept in the editor when a save fails or conflicts (MacRetainedNoteBanner).
/// </summary>
public sealed partial class MainWindow
{
    private (string Heading, DateTimeOffset At)? _pendingHeading;
    private bool _inspectorBeforeFocus;

    private void InitializeEditorChrome()
    {
        Editor.AttachRequested += async (_, _) =>
        {
            if (_session is { } session) await AttachFileAsync(session);
        };
        Editor.FindRequested += (_, _) => OpenFind();
        Editor.Problem += (_, message) => ShowStatus(InfoBarSeverity.Warning, "Editor", message);
        Editor.ResolveNote = target => _library?.FindLinkTarget(target);
        Editor.FocusModeChanged += (_, on) => ApplyFocusMode(on);
        // Registered after the layout's own handlers, so focus mode wins.
        Workspace.SizeChanged += (_, _) => ReapplyFocusMode();
        InspectorPane.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => ReapplyFocusMode());
        // MacWorkspaceView: the sidebar button leaves focus mode with the sidebar shown.
        SidebarToggleButton.Click += (_, _) =>
        {
            if (!Editor.FocusMode) return;
            if (_settings.SidebarHidden)
            {
                _settings.SidebarHidden = false;
                _settings.Save();
            }
            Editor.SetFocusMode(false);
        };
    }

    private void ApplyFocusMode(bool on)
    {
        if (on)
        {
            _inspectorBeforeFocus = InspectorPane.Visibility == Visibility.Visible;
            if (_inspectorBeforeFocus) ShowInspector(false);
            ReapplyFocusMode();
            return;
        }
        ApplyCollectionVisibility();
        ApplyWorkspaceLayout();
        if (_inspectorBeforeFocus) ShowInspector(true);
    }

    private void ReapplyFocusMode()
    {
        if (!Editor.FocusMode) return;
        Workspace.ColumnDefinitions[0].Width = new GridLength(0);
        Workspace.ColumnDefinitions[1].Width = new GridLength(0);
        SidebarPane.Visibility = Visibility.Collapsed;
        ListPane.Visibility = Visibility.Collapsed;
        if (InspectorPane.Visibility == Visibility.Visible) InspectorColumn.Width = new GridLength(300);
    }

    /// <summary>The ⋯ menu's Focus Mode item (MacWorkspaceView noteActions).</summary>
    private void AddFocusModeItem(MenuFlyout menu)
    {
        var item = new MenuFlyoutItem
        {
            Text = Editor.FocusMode ? "Exit Focus Mode" : "Focus Mode",
            Icon = new FontIcon { Glyph = Editor.FocusMode ? "" : "" },
        };
        item.Click += (_, _) => Editor.SetFocusMode(!Editor.FocusMode);
        menu.Items.Insert(Math.Min(1, menu.Items.Count), item);
    }

    /// <summary>Handles the heading part of a link. Returns true when the
    /// link stays in the open note (<c>[[#Heading]]</c>); otherwise remembers
    /// the heading to reveal once the linked note opens.</summary>
    private bool FollowHeading(string target, bool isWiki)
    {
        var (note, heading) = HeadingLinks.Split(isWiki ? target : SafeUnescape(target));
        _pendingHeading = heading is null ? null : (heading, DateTimeOffset.UtcNow);
        if (note.Length > 0 || heading is null) return false;
        _pendingHeading = null;
        if (!Editor.RevealHeading(heading)) ShowStatus(InfoBarSeverity.Informational, "Heading not found", $"This note has no heading “{heading}”.");
        return true;
    }

    private static string SafeUnescape(string value)
    {
        try
        {
            return Uri.UnescapeDataString(value);
        }
        catch (UriFormatException)
        {
            return value;
        }
    }

    /// <summary>After a note opens: scrolls to the heading its link named.</summary>
    private void RevealPendingHeading()
    {
        if (_pendingHeading is not { } pending) return;
        _pendingHeading = null;
        // Only the note the link opened (a failed lookup leaves nothing to reveal later).
        if (DateTimeOffset.UtcNow - pending.At > TimeSpan.FromSeconds(10)) return;
        var heading = pending.Heading;
        if (!Editor.RevealHeading(heading)) ShowStatus(InfoBarSeverity.Informational, "Heading not found", $"The linked heading “{heading}” no longer exists.");
    }

    /// <summary>MacRetainedNoteBanner "Export text…": saves the editor's text
    /// (which was not written to the note) to a file outside the vault.</summary>
    private async void ExportRetained_Click(object sender, RoutedEventArgs e)
    {
        if (_session is not { } session || _library is not { } library) return;
        var content = session.Document.Serialize();
        var title = Zerus.Core.NoteOperations.AppleTitle(session.RelativePath, content);
        var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(AppWindow.Id) { SuggestedFileName = (title.Length == 0 ? "Note" : title) + " retained" };
        picker.FileTypeChoices.Add("Markdown", [".md"]);
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        var full = Path.GetFullPath(file.Path);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(library.Root)) + Path.DirectorySeparatorChar;
        if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            ShowStatus(InfoBarSeverity.Warning, "Choose a folder outside the vault", "Export the retained text outside this vault so its saved files stay unchanged.");
            return;
        }
        try
        {
            var vault = library.Root;
            var drafts = Recovery.NoteDraftQueue.Store;
            await Task.Run(() =>
            {
                // Refuses the private drafts folder too, and verifies the written bytes.
                if (drafts is not null) drafts.ExportText(vault, content, full);
                else Zerus.Core.NoteEdit.AtomicWrite(full, content, expectedRevision: null);
            });
            ShowStatus(InfoBarSeverity.Success, "Your current text was exported", full);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Zerus.Core.EditException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't export the text", error.Message);
        }
    }
}
