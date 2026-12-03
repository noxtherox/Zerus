using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Properties;
using Zerus.Core;
using Zerus.Core.Properties;

namespace Zerus.App;

/// <summary>
/// Settings › Properties pane (MacPaneSettingsView) and Settings ›
/// Maintenance › Repair relations (MacRelationRepairView). Both act on the
/// open vault and refresh every window on it.
/// </summary>
internal sealed partial class SettingsWindow
{
    /// <summary>UI tests: opens Settings on one page.</summary>
    internal static void ShowSinglePage(string page)
    {
        ShowSingle();
        // Select the page's sidebar item (which shows it); a sub-page without
        // one (e.g. Repair relations) is shown directly.
        if (_open?._navigation is { } navigation
            && navigation.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(item => string.Equals(item.Tag as string, page, StringComparison.OrdinalIgnoreCase)) is { } item)
        {
            navigation.SelectedItem = item;
            if (_currentPage != (string)item.Tag) _open.Show((string)item.Tag);
        }
        else
        {
            _open?.Show(page);
        }
    }

    private static void BuildPropertiesPane(StackPanel panel)
    {
        Header(panel, "Properties pane");
        if (Vault?.Invoke() is not { } vault)
        {
            panel.Children.Add(Caption("Open a vault to arrange its properties pane."));
            return;
        }
        panel.Children.Add(Caption("Drag a section onto another, or use its buttons or the ⋯ menu on each heading in the inspector, to reorder. Click a heading to collapse or expand it. Saved for all notes in this vault (.zerus/properties-pane.json)."));
        var rows = new StackPanel { Spacing = 4, Margin = new Thickness(0, 8, 0, 0) };
        var issue = PropertiesUi.Issue();
        var busy = false;
        void Render()
        {
            rows.Children.Clear();
            PaneLayout layout;
            var ready = true;
            try
            {
                layout = PropertiesPane.Read(vault.Root);
            }
            catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
            {
                layout = PaneLayout.Default;
                issue.Text = error.Message;
                ready = false;
            }
            foreach (var section in layout.Order)
            {
                var collapsed = layout.Collapsed.Contains(section);
                var title = PaneLayout.Title(section);
                var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(0, 2, 0, 2) };
                foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto })
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
                // MacPaneHeader.onDrag / MacPaneDrop, as in the inspector: drop a section on another to take its place.
                var grip = new FontIcon { Glyph = "", FontSize = 14, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
                ToolTipService.SetToolTip(grip, "Drag to reorder");
                row.Children.Add(grip);

                var toggle = new Button { Content = (collapsed ? "▸ " : "▾ ") + title, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, IsEnabled = ready && !busy };
                AutomationProperties.SetName(toggle, (collapsed ? "Expand " : "Collapse ") + title);
                toggle.Click += async (_, _) => await Change(new PaneChange.Collapse(section, !collapsed));
                PaneSettingsDrag(row, toggle, section, ready && !busy, dragged => Change(new PaneChange.Move(dragged, section)));
                Grid.SetColumn(toggle, 1);
                row.Children.Add(toggle);
                var state = Caption(collapsed ? "Collapsed" : "Expanded");
                state.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(state, 2);
                row.Children.Add(state);
                var up = new Button { Content = new FontIcon { Glyph = "", FontSize = 12 }, IsEnabled = ready && !busy && layout.Order[0] != section };
                AutomationProperties.SetName(up, "Move " + title + " up");
                up.Click += async (_, _) => await Change(new PaneChange.MoveBy(section, -1));
                Grid.SetColumn(up, 3);
                row.Children.Add(up);
                var down = new Button { Content = new FontIcon { Glyph = "", FontSize = 12 }, IsEnabled = ready && !busy && layout.Order[^1] != section };
                AutomationProperties.SetName(down, "Move " + title + " down");
                down.Click += async (_, _) => await Change(new PaneChange.MoveBy(section, 1));
                Grid.SetColumn(down, 4);
                row.Children.Add(down);
                rows.Children.Add(row);
            }
        }
        async Task Change(PaneChange change)
        {
            if (busy) return;
            busy = true;
            issue.Text = string.Empty;
            try
            {
                await Task.Run(() => PropertiesPane.Change(vault.Root, change));
            }
            catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
            {
                issue.Text = error.Message;
            }
            busy = false;
            PropertiesUi.LayoutChanged(vault.Root);
            Render();
        }
        panel.Children.Add(rows);
        panel.Children.Add(issue);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        var reset = new Button { Content = "Reset pane layout" };
        reset.Click += async (_, _) => await Change(new PaneChange.Reset());
        var refresh = new Button { Content = "Refresh" };
        refresh.Click += (_, _) =>
        {
            issue.Text = string.Empty;
            Render();
            PropertiesUi.LayoutChanged(vault.Root);
        };
        buttons.Children.Add(reset);
        buttons.Children.Add(refresh);
        panel.Children.Add(buttons);
        Render();
        // UI tests: ZERUS_TEST_PANE_DRAG=<dragged>><target> (section ids) runs the drop path once.
        if (App.Automation && Environment.GetEnvironmentVariable("ZERUS_TEST_PANE_DRAG") is { Length: > 0 } request && !_paneDragTested
            && request.Split('>') is [var from, var to] && PaneSectionById(from) is { } dragged && PaneSectionById(to) is { } target)
        {
            _paneDragTested = true;
            _ = Change(new PaneChange.Move(dragged, target));
        }
    }

    private static bool _paneDragTested;

    private const string PaneDragPrefix = "zerus-pane-section:";

    /// <summary>Makes a Settings › Properties pane row draggable onto the others
    /// (the inspector's heading drag, MainWindow.PaneDrag).</summary>
    private static void PaneSettingsDrag(Grid row, Button title, PaneSection section, bool ready, Func<PaneSection, Task> drop)
    {
        row.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        row.AllowDrop = true;
        foreach (var source in new UIElement[] { row, title })
        {
            source.CanDrag = ready;
            source.DragStarting += (_, args) =>
            {
                args.Data.SetText(PaneDragPrefix + PaneLayout.Id(section));
                args.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
            };
        }
        row.DragOver += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                if (ready && await DraggedSection(args.DataView) is { } dragged && dragged != section)
                {
                    args.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
                    args.DragUIOverride.Caption = "Move to " + PaneLayout.Title(section);
                }
            }
            finally
            {
                deferral.Complete();
            }
        };
        row.Drop += async (_, args) =>
        {
            if (ready && await DraggedSection(args.DataView) is { } dragged && dragged != section) await drop(dragged);
        };
    }

    private static async Task<PaneSection?> DraggedSection(Windows.ApplicationModel.DataTransfer.DataPackageView data)
    {
        if (!data.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text)) return null;
        var text = await data.GetTextAsync();
        return text.StartsWith(PaneDragPrefix, StringComparison.Ordinal) ? PaneSectionById(text[PaneDragPrefix.Length..]) : null;
    }

    private static PaneSection? PaneSectionById(string id)
    {
        foreach (var candidate in Enum.GetValues<PaneSection>())
        {
            if (PaneLayout.Id(candidate) == id) return candidate;
        }
        return null;
    }

    private static void BuildMaintenance(StackPanel panel)
    {
        Header(panel, "Maintenance");
        if (Vault?.Invoke() is not { } vault)
        {
            panel.Children.Add(Caption("Open a vault to check its relations."));
            return;
        }
        panel.Children.Add(PropertiesUi.Heading("Repair relations"));
        panel.Children.Add(Caption("Review relation definitions left behind after notes moved between folders. Only unambiguous relations are restored; unresolved values stay unchanged."));
        var results = new StackPanel { Spacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        var issue = PropertiesUi.Issue();
        var progress = new ProgressRing { IsActive = false, Width = 18, Height = 18 };
        var review = new Button { Content = "Review repairs" };
        var apply = new Button { Content = "Apply reviewed repairs", Style = (Style)Application.Current.Resources["AccentButtonStyle"], Visibility = Visibility.Collapsed };
        SchemaReview? plan = null;
        void Busy(bool on)
        {
            progress.IsActive = on;
            review.IsEnabled = !on;
            apply.IsEnabled = !on && plan?.HasChanges == true;
        }
        review.Click += async (_, _) =>
        {
            Busy(true);
            issue.Text = string.Empty;
            results.Children.Clear();
            plan = null;
            apply.Visibility = Visibility.Collapsed;
            try
            {
                if (!await PropertiesUi.SaveAllAsync(vault.Root))
                {
                    throw new NoteOperationException("Save the current note and finish other changes before reviewing relations.");
                }
                plan = await Task.Run(() => RelationRepair.Prepare(SchemaSnapshot.Load(vault.Root)));
                results.Children.Add(PropertiesUi.ReviewPanel(plan, "No unambiguous repairs found.", "Affected notes"));
                review.Content = "Review again";
                apply.Visibility = plan.HasChanges ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException or VaultException)
            {
                issue.Text = error.Message;
            }
            Busy(false);
        };
        apply.Click += async (_, _) =>
        {
            if (plan is not { } reviewed) return;
            Busy(true);
            issue.Text = string.Empty;
            try
            {
                if (!await PropertiesUi.SaveAllAsync(vault.Root))
                {
                    throw new NoteOperationException("Save or resolve open drafts and finish other vault changes before applying these changes.");
                }
                // MacRelationRepair applyMacSchemaMaintenance: a retained draft refuses the change.
                var drafts = Recovery.NoteDraftQueue.Store;
                await Task.Run(() =>
                {
                    Recovery.NoteDraftQueue.Flush();
                    SchemaMaintenance.Apply(reviewed, drafts);
                });
                await PropertiesUi.ChangedAsync(vault.Root);
                plan = null;
                apply.Visibility = Visibility.Collapsed;
                results.Children.Clear();
                results.Children.Add(PropertiesUi.Heading("Reviewed repairs saved"));
            }
            catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException or VaultException)
            {
                issue.Text = error.Message;
            }
            Busy(false);
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(review);
        buttons.Children.Add(apply);
        buttons.Children.Add(progress);
        panel.Children.Add(buttons);
        panel.Children.Add(issue);
        panel.Children.Add(results);
    }
}
