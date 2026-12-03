using Microsoft.UI.Xaml.Controls;
using Zerus.App.Links;
using Zerus.App.Models;
using Zerus.Core.Search;

namespace Zerus.App;

/// <summary>
/// Opening note and task results of Search Everything like the Mac
/// (MacSearchView <c>open</c>): a note result is matched again after a
/// rescan, by its stable id when it has a unique one
/// (<c>MacWorkspace.openSearchNote</c>); a task result opens the task editor.
/// </summary>
public sealed partial class MainWindow
{
    private async Task OpenSearchNoteAsync(SearchItem item)
    {
        if (_library is not { } library) return;
        await ReconcileAsync();
        if (!ReferenceEquals(library, _library)) return;
        if (SearchNoteOpen.Resolve(library.LinkCandidates, item.TargetId, item.StableId) is not { } note)
        {
            ShowStatus(InfoBarSeverity.Warning, "Couldn't open this result", SearchNoteOpen.ChangedMessage);
            return;
        }
        ActivateNotePath(note.Path);
    }

    private async Task OpenSearchTaskAsync(string id)
    {
        if (FolderList.ItemsSource is not BindableItems folders || folders.OfType<FolderItem>().FirstOrDefault(item => item.Kind == CollectionKind.Tasks) is not { } tasks) return;
        FolderList.SelectedItem = tasks;
        if (_tasksView is { } view && !await view.OpenTaskAsync(id))
        {
            ShowStatus(InfoBarSeverity.Warning, "Couldn't open this task", TasksView.MissingTask);
        }
    }
}
