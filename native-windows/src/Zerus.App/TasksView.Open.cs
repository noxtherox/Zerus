using Microsoft.UI.Xaml;

namespace Zerus.App;

internal sealed partial class TasksView
{
    public const string MissingTask = "This task is no longer in the vault. Export its draft or save it as a new task.";

    /// <summary>A task result in Search Everything (MacSearchView <c>.task</c>
    /// → <c>reloadTask</c> + MacTaskEditor): re-reads the tasks and opens the
    /// task's editor. False when the task is no longer in the vault.</summary>
    public async Task<bool> OpenTaskAsync(string id)
    {
        if (!IsLoaded)
        {
            var loaded = new TaskCompletionSource();
            void Handler(object sender, RoutedEventArgs args)
            {
                Loaded -= Handler;
                loaded.TrySetResult();
            }
            Loaded += Handler;
            await loaded.Task;
        }
        Reload();
        if (_data?.Tasks.FirstOrDefault(task => task.Id == id) is not { } task) return false;
        await EditAsync(task);
        return true;
    }
}
