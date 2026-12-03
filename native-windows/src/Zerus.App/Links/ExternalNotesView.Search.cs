using Microsoft.UI.Xaml;

namespace Zerus.App.Links;

internal sealed partial class ExternalNotesView
{
    /// <summary>Selects and opens a tracked file (a Search Everything result).</summary>
    public async Task ShowAsync(Guid id)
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
        if (_entries.FirstOrDefault(entry => entry.Id == id) is { } found) await OpenEntryAsync(found);
    }
}
