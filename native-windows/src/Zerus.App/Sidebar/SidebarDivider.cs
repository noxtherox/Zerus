using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Models;

namespace Zerus.App.Sidebar;

/// <summary>
/// A line between the sidebar's groups: the shortcuts, the vault folders, and
/// Archive and Trash. Not a <see cref="FolderItem"/>, so code that reads the
/// rows through <c>OfType&lt;FolderItem&gt;</c> skips it; its container is
/// disabled, so it can't be selected, focused or dragged.
/// </summary>
internal sealed class SidebarDivider
{
    /// <summary>The rows to show: a divider before each row that starts a group.</summary>
    public static IEnumerable<object> Interleave(IEnumerable<FolderItem> rows)
    {
        foreach (var row in rows)
        {
            if (row.DividerAbove) yield return new SidebarDivider();
            yield return row;
        }
    }
}

/// <summary>Picks the divider template for <see cref="SidebarDivider"/> rows.</summary>
internal sealed partial class SidebarTemplateSelector(DataTemplate row, DataTemplate divider) : DataTemplateSelector
{
    protected override DataTemplate SelectTemplateCore(object item) => item is SidebarDivider ? divider : row;

    protected override DataTemplate SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}
