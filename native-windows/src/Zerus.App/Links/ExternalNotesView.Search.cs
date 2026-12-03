using Microsoft.UI.Xaml;

namespace Zerus.App.Links;

internal sealed partial class ExternalNotesView
{
    /// <summary>Selects and opens a tracked file (a Search Everything
    /// result); false when it is no longer tracked.</summary>
    public async Task<bool> ShowAsync(Guid id)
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
        Reload(id);
        if (_entries.FirstOrDefault(entry => entry.Id == id) is not { } found) return false;
        await OpenEntryAsync(found);
        return true;
    }
}
