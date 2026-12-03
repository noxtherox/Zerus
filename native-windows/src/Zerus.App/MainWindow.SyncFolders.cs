using Zerus.App.Models;

namespace Zerus.App;

/// <summary>
/// Folders and folder icons changed outside this window (MacWorkspace.apply:
/// <c>adoptFolderIcons</c> and <c>folders</c> on every rescan). Runs on each
/// watcher check (file events, window activation and the 60 s poll); the
/// sidebar is rebuilt only when the folder tree or <c>.zerus/type-icons.json</c>
/// differ, keeping the selection, collapsed and kept-open folders. Note
/// defaults (<c>.zerus/note-defaults.json</c>) need no refresh: every use
/// reads the file.
/// </summary>
public sealed partial class MainWindow
{
    private bool _refreshingFolders;

    private async Task RefreshOutsideFoldersAsync()
    {
        if (_library is not { } library || _refreshingFolders) return;
        _refreshingFolders = true;
        try
        {
            var before = library.DiskFolders;
            var (folders, icons) = await Task.Run(() =>
            {
                library.RefreshFolders();
                return (library.DiskFolders, FolderIcons.Load(library.Root));
            });
            if (!ReferenceEquals(library, _library)) return;
            var foldersChanged = !before.SequenceEqual(folders, StringComparer.Ordinal);
            var iconsChanged = _folderIcons is { } shown && !SameIcons(shown, icons);
            if (!foldersChanged && !iconsChanged) return;
            if (iconsChanged) _folderIcons = icons;
            _applyingOutsideChanges = true;
            try
            {
                var index = NoteList.SelectedIndex;
                RefreshSidebar(selectKey: null);
                RefreshNotes(selectPath: (NoteList.SelectedItem as NoteItem)?.Note.Path, fallbackIndex: index);
            }
            finally
            {
                _applyingOutsideChanges = false;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            App.Log(error);
        }
        finally
        {
            _refreshingFolders = false;
        }
    }

    private static bool SameIcons(Dictionary<string, string> left, Dictionary<string, string> right) =>
        left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out var value) && value == pair.Value);
}
