using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Editor;
using Zerus.App.Links;
using Zerus.Core;
using Zerus.Core.Links;

namespace Zerus.App;

/// <summary>
/// Following a link (<c>MacWorkspace.follow</c>) from the main editor (which
/// also shows Links and Files notes) and the External Notes editor
/// (<c>workspace.follow</c> in MacExternalNotesView). <see cref="NoteLinkResolver"/>
/// decides what the link names: a stored attachment or another vault file
/// opens in the preview window, a web address in its app, a heading in the
/// editor it was clicked in, and a single note (archived ones included) in
/// the collection that lists it.
/// </summary>
public sealed partial class MainWindow
{
    /// <param name="source">The editor the link was clicked in (its headings).</param>
    /// <param name="currentPath">The vault note holding the link: relative links,
    /// attachments and the folder for a new linked note.</param>
    /// <param name="currentContent">That note's content (its stored attachments).</param>
    private async Task FollowLinkAsync(string target, bool isWiki, NoteEditor source, string? currentPath, string? currentContent)
    {
        if (_library is not { } library) return;
        var result = NoteLinkResolver.Resolve(target, isWiki, currentPath, currentContent, library.Root, library.LinkCandidates);
        ReportFollow(target, result);
        switch (result.Action)
        {
            case NoteLinkAction.Attachment:
                var attachment = LinkUi.Full(library.Root, result.Value!);
                if (!File.Exists(attachment))
                {
                    ShowStatus(InfoBarSeverity.Warning, "File unavailable", $"{result.Value} could not be found in the vault.");
                    return;
                }
                PreviewWindow.Show(attachment, result.Value!);
                return;
            case NoteLinkAction.Web:
                if (Uri.TryCreate(result.Value, UriKind.Absolute, out var uri)) await Windows.System.Launcher.LaunchUriAsync(uri);
                return;
            case NoteLinkAction.Heading:
                if (!source.RevealHeading(result.Value!)) ShowStatus(InfoBarSeverity.Informational, "Heading not found", $"This note has no heading “{result.Value}”.");
                return;
            case NoteLinkAction.File:
                PreviewWindow.Show(result.Value!, Path.GetRelativePath(library.Root, result.Value!).Replace(Path.DirectorySeparatorChar, '/'));
                return;
            case NoteLinkAction.Note:
                if (!await LeaveSearchExternalForNoteAsync(source)) return;
                OpenLinkedNote(result.Note!, result.Heading, source);
                return;
            case NoteLinkAction.OfferCreate:
                if (!await LeaveSearchExternalForNoteAsync(source)) return;
                await OfferMissingNoteAsync(result.Value!, currentPath);
                return;
            default:
                ShowStatus(InfoBarSeverity.Informational, "Couldn't open this link", result.Value ?? NoteLinkResolver.NotFoundMessage);
                return;
        }
    }

    /// <summary>UI tests: each followed link's outcome is appended to
    /// <c>ZERUS_TEST_EDITOR_REPORT</c> ("follow &lt;target&gt; → &lt;action&gt; &lt;note or value&gt;").</summary>
    private static void ReportFollow(string target, NoteLinkResult result)
    {
        if (!App.Automation || Environment.GetEnvironmentVariable("ZERUS_TEST_EDITOR_REPORT") is not { Length: > 0 } report) return;
        var detail = result.Note is { } note ? note.Path + (result.Heading is { } heading ? "#" + heading : string.Empty) : result.Value;
        File.AppendAllText(report, $"follow {target} → {result.Action} {detail}{Environment.NewLine}");
    }

    /// <summary>Opens a linked note in the main editor (MacWorkspace.openLinkedNote),
    /// then reveals the heading the link named.</summary>
    private void OpenLinkedNote(ScannedNote note, string? heading, NoteEditor source)
    {
        _pendingHeading = heading is null ? null : (heading, DateTimeOffset.UtcNow);
        if (ReferenceEquals(source, Editor) && note.Path == _session?.RelativePath && ShownSpecialView is null)
        {
            RevealPendingHeading();
            return;
        }
        ActivateNotePath(note.Path);
    }

    /// <summary>The sidebar row that lists a note when the current one
    /// doesn't (MacWorkspace.openNote): Trash, Links or Files for managed
    /// notes, its folder when filed, else All notes. Archived notes go to
    /// Archive, the only collection that lists them here.</summary>
    private static string NoteCollectionKey(ScannedNote note) =>
        NoteOperations.IsTrashed(note.Path) ? "Trash"
        : note.Path.StartsWith(SavedLinks.Folder + "/", StringComparison.Ordinal) ? "Links"
        : note.Path.StartsWith(".zerus/files/", StringComparison.Ordinal) ? "Files"
        : note.Archived ? "Archive"
        : note.Path.Contains('/', StringComparison.Ordinal) && !note.Path.StartsWith(".zerus/", StringComparison.Ordinal) ? "folder:" + note.Folder
        : "All";

    /// <summary>Links in the External Notes editor follow like the main
    /// editor's (Links and Files notes open in the main editor).</summary>
    private void WireLinkFollowing(FrameworkElement view)
    {
        if (view is ExternalNotesView external)
        {
            // MacExternalNotesView onLink → workspace.follow: resolved like the main editor's note.
            external.FollowLink = (target, isWiki, editor) => FollowLinkAsync(target, isWiki, editor, _session?.RelativePath, _session?.Document.Serialize());
        }
    }
}
