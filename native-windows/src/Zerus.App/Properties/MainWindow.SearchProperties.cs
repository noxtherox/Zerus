using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.Core.Search;

namespace Zerus.App;

/// <summary>
/// Search Everything's property filter (MacSearchView "Property" chip and
/// "Exact value" field): choices are the properties of the current results;
/// with one chosen, only notes holding it (and, when typed, that value) match.
/// With Tasks chosen, the Mac's "Status" and "Priority" chips appear too.
/// </summary>
public sealed partial class MainWindow
{
    private string SearchPropertyFilter => (SearchProperty.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;

    /// <summary>Refills the property choices from <paramref name="result"/>,
    /// keeping the chosen property (called while filters are being rebuilt).</summary>
    private void FillSearchProperties(SearchResult result)
    {
        var chosen = SearchPropertyFilter;
        RefillSearchChoices(SearchProperty, "Any property",
            result.Properties.Append(chosen).Where(name => name.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.CurrentCultureIgnoreCase).ToList());
        SearchValue.Visibility = chosen.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Replaces a filter's choices with "<paramref name="any"/>" plus
    /// <paramref name="names"/>, keeping the chosen one (else "any"). Nothing
    /// changes when the choices are the same, and the refill is deferred:
    /// clearing a ComboBox from inside its own SelectionChanged fails in WinUI
    /// with "Catastrophic failure".
    /// </summary>
    private void RefillSearchChoices(ComboBox box, string any, List<string> names)
    {
        if (box.Items.Count > 0 && box.Items.OfType<ComboBoxItem>().Skip(1).Select(item => (string)item.Tag).SequenceEqual(names)) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            var building = _buildingSearchFilters;
            _buildingSearchFilters = true;
            var chosen = (box.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;
            box.Items.Clear();
            box.Items.Add(new ComboBoxItem { Content = any, Tag = string.Empty });
            foreach (var name in names) box.Items.Add(new ComboBoxItem { Content = name, Tag = name });
            box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == chosen) ?? box.Items[0];
            if (ReferenceEquals(box, SearchProperty)) SearchValue.Visibility = SearchPropertyFilter.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _buildingSearchFilters = building;
        });
    }

    private void SearchValue_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_buildingSearchFilters) RunSearch();
    }

    /// <summary>The chosen task status or priority; applied only while the
    /// kind is Tasks, where the Mac shows these chips.</summary>
    private string SearchTaskFilter(ComboBox box) =>
        SearchTasksChosen && (box.SelectedItem as ComboBoxItem)?.Tag is string value ? value : string.Empty;

    private bool SearchTasksChosen => (SearchKind.SelectedItem as ComboBoxItem)?.Tag is Zerus.Core.Search.SearchKind.Tasks;

    /// <summary>Fills the Mac's choices once: Any status, Open, Completed and
    /// Any priority, None, Low, Medium, High.</summary>
    private void FillSearchTaskFilters()
    {
        foreach (var (tag, label) in new[] { ("", "Any status"), ("open", "Open"), ("completed", "Completed") })
        {
            SearchStatus.Items.Add(new ComboBoxItem { Content = label, Tag = tag });
        }
        foreach (var (tag, label) in new[] { ("", "Any priority"), ("none", "None"), ("low", "Low"), ("medium", "Medium"), ("high", "High") })
        {
            SearchPriority.Items.Add(new ComboBoxItem { Content = label, Tag = tag });
        }
        SearchStatus.SelectedIndex = SearchPriority.SelectedIndex = 0;
    }

    private void ShowSearchTaskFilters() =>
        SearchStatus.Visibility = SearchPriority.Visibility = SearchTasksChosen ? Visibility.Visible : Visibility.Collapsed;
}
