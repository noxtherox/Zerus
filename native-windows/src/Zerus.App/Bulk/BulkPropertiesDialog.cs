using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Models;
using Zerus.Core;
using Zerus.Core.Bulk;

namespace Zerus.App.Bulk;

/// <summary>
/// Edit properties… for the selected notes (macOS MacBulkEditor): only
/// properties every selected note shares; Set, Clear, and Add/Remove for
/// multiple-value lists and relations (a note picker; paired inverses change
/// in the same transaction); Review changes shows the notes that change and
/// those skipped before anything is written.
/// </summary>
internal static class BulkPropertiesDialog
{
    public static async Task<BulkPlan?> ShowAsync(XamlRoot xamlRoot, VaultLibrary library, IReadOnlyList<string> paths)
    {
        var root = library.Root;
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = $"Update {BulkUi.Plural(paths.Count, "note", "notes")}",
            PrimaryButtonText = "Review changes",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
            RequestedTheme = BulkUi.Theme,
        };
        var issue = BulkUi.Error(string.Empty);
        var edit = new StackPanel { Spacing = 12, MinWidth = 480 };
        edit.Children.Add(BulkUi.Caption("Only properties shared by every selected note are available. Relations keep their paired links synchronized."));
        dialog.Content = BulkUi.Scroll(edit, 520);

        BulkSnapshot? snapshot = null;
        List<BulkDefinition> fields = [];
        try
        {
            (snapshot, fields) = await Task.Run(() =>
            {
                var loaded = BulkSnapshot.Load(root, Vault.Scan(root, (_, _) => { }));
                return (loaded, loaded.CommonProperties(paths));
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or VaultException)
        {
            issue.Text = error.Message;
        }

        var changes = new List<BulkPropertyChange>();
        var changeList = new StackPanel { Spacing = 4 };
        var property = new ComboBox { Header = "Property", PlaceholderText = "Choose property", MinWidth = 260 };
        foreach (var field in fields) property.Items.Add(new ComboBoxItem { Content = field.Name, Tag = field.Name });
        var operation = new ComboBox { Header = "Action", MinWidth = 160 };
        var valueHost = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, IsTabStop = false };
        var add = new Button { Content = "Add change", IsEnabled = false };
        Func<BulkValue?>? read = null;

        BulkDefinition? Field() => fields.FirstOrDefault(field => field.Name == (property.SelectedItem as ComboBoxItem)?.Tag as string);
        BulkOperation Operation() => (operation.SelectedItem as ComboBoxItem)?.Tag is BulkOperation chosen ? chosen : BulkOperation.Set;

        void BuildValue()
        {
            read = null;
            valueHost.Content = null;
            if (Field() is not { } field || Operation() == BulkOperation.Clear) return;
            switch (field.Type)
            {
                case PropertyType.Checkbox:
                    var box = new CheckBox { Content = "Checked" };
                    valueHost.Content = box;
                    read = () => BulkValue.FromCheckbox(box.IsChecked == true);
                    break;
                case PropertyType.List:
                    var options = new StackPanel { Spacing = 2 };
                    var multiple = field.Multiple;
                    foreach (var option in field.Options)
                    {
                        var choice = new CheckBox { Content = option, Tag = option };
                        choice.Checked += (_, _) =>
                        {
                            if (multiple) return;
                            foreach (var other in options.Children.OfType<CheckBox>().Where(other => !ReferenceEquals(other, choice))) other.IsChecked = false;
                        };
                        options.Children.Add(choice);
                    }
                    valueHost.Content = BulkUi.Scroll(options, 160);
                    read = () =>
                    {
                        var chosen = options.Children.OfType<CheckBox>().Where(choice => choice.IsChecked == true).Select(choice => (string)choice.Tag).ToList();
                        if (multiple) return BulkValue.FromList(chosen.Order(StringComparer.Ordinal));
                        return chosen.Count == 0 ? null : BulkValue.FromText(chosen[0]);
                    };
                    break;
                case PropertyType.Relation:
                    // MacBulkEditor: notes in the relation's folder (the selected
                    // notes excluded); paired inverses change with the batch.
                    var relationMultiple = field.RelationMultiple;
                    var candidates = snapshot!.RelationCandidates(field, paths);
                    var targets = new StackPanel { Spacing = 2 };
                    var filter = new TextBox { PlaceholderText = "Filter notes", Header = relationMultiple ? "Notes" : "Note" };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(filter, "Filter related notes");
                    foreach (var (path, title, reference) in candidates)
                    {
                        var target = new CheckBox { Content = title, Tag = reference };
                        ToolTipService.SetToolTip(target, path);
                        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(target, title);
                        target.Checked += (_, _) =>
                        {
                            if (relationMultiple) return;
                            foreach (var other in targets.Children.OfType<CheckBox>().Where(other => !ReferenceEquals(other, target))) other.IsChecked = false;
                        };
                        targets.Children.Add(target);
                    }
                    filter.TextChanged += (_, _) =>
                    {
                        var query = filter.Text.Trim();
                        foreach (var target in targets.Children.OfType<CheckBox>())
                        {
                            target.Visibility = query.Length == 0 || ((string)target.Content).Contains(query, StringComparison.CurrentCultureIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
                        }
                    };
                    var relationPanel = new StackPanel { Spacing = 6 };
                    relationPanel.Children.Add(filter);
                    relationPanel.Children.Add(candidates.Count == 0 ? BulkUi.Caption("No notes can be linked from this relation’s folder.") : BulkUi.Scroll(targets, 170));
                    valueHost.Content = relationPanel;
                    read = () =>
                    {
                        var chosen = targets.Children.OfType<CheckBox>().Where(target => target.IsChecked == true).Select(target => (string)target.Tag).Order(StringComparer.Ordinal).ToList();
                        if (relationMultiple) return chosen.Count == 0 ? null : BulkValue.FromList(chosen);
                        return chosen.Count == 0 ? null : BulkValue.FromText(chosen[0]);
                    };
                    break;
                case PropertyType.Date:
                    var date = new CalendarDatePicker { Header = "Date", PlaceholderText = "Choose a date" };
                    valueHost.Content = date;
                    read = () => date.Date is { } day ? BulkValue.FromText(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) : null;
                    break;
                case PropertyType.Number:
                    var number = new TextBox { Header = "Value", PlaceholderText = "Number" };
                    valueHost.Content = number;
                    read = () => double.TryParse(number.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out _)
                        ? BulkValue.FromNumber(number.Text)
                        : throw new NoteOperationException("Enter a number.");
                    break;
                default:
                    var text = new TextBox { Header = "Value" };
                    valueHost.Content = text;
                    read = () => BulkValue.FromText(text.Text);
                    break;
            }
        }

        property.SelectionChanged += (_, _) =>
        {
            operation.Items.Clear();
            if (Field() is not { } field)
            {
                add.IsEnabled = false;
                return;
            }
            foreach (var kind in Enum.GetValues<BulkOperation>().Where(kind => kind is BulkOperation.Set or BulkOperation.Clear || field.Multiple || field.RelationMultiple))
            {
                operation.Items.Add(new ComboBoxItem { Content = kind.ToString(), Tag = kind });
            }
            operation.SelectedIndex = 0;
            add.IsEnabled = true;
            BuildValue();
        };
        operation.SelectionChanged += (_, _) => BuildValue();

        void RenderChanges()
        {
            changeList.Children.Clear();
            foreach (var change in changes)
            {
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(BulkUi.Body($"{change.Name} · {change.Operation}{(change.Value is { } value ? ": " + value.Display : string.Empty)}"));
                var remove = new Button { Content = new FontIcon { Glyph = "", FontSize = 11 }, Padding = new Thickness(6, 4, 6, 4) };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remove, "Remove change " + change.Name);
                remove.Click += (_, _) =>
                {
                    changes.RemoveAll(item => item.Id == change.Id);
                    RenderChanges();
                };
                Grid.SetColumn(remove, 1);
                row.Children.Add(remove);
                changeList.Children.Add(row);
            }
            dialog.IsPrimaryButtonEnabled = changes.Count > 0 && snapshot is not null;
        }

        add.Click += (_, _) =>
        {
            if (Field() is not { } field) return;
            try
            {
                var kind = Operation();
                BulkValue? value = null;
                if (kind != BulkOperation.Clear)
                {
                    value = read?.Invoke() ?? throw new NoteOperationException("Choose a value first.");
                }
                var change = new BulkPropertyChange(field.Name, kind, value);
                changes.RemoveAll(item => item.Id == change.Id);
                changes.Add(change);
                issue.Text = string.Empty;
                RenderChanges();
            }
            catch (NoteOperationException error)
            {
                issue.Text = error.Message;
            }
        };

        if (snapshot is not null && fields.Count == 0)
        {
            edit.Children.Add(BulkUi.Body("These notes have no shared editable property definitions. Add folder definitions first."));
        }
        else if (snapshot is not null)
        {
            var pickers = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            pickers.Children.Add(property);
            pickers.Children.Add(operation);
            edit.Children.Add(pickers);
            edit.Children.Add(valueHost);
            edit.Children.Add(add);
            edit.Children.Add(changeList);
        }
        edit.Children.Add(issue);

        BulkPlan? plan = null;
        BulkPlan? applied = null;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            if (snapshot is null) return;
            if (plan is null)
            {
                args.Cancel = true;
                try
                {
                    plan = snapshot.Plan(paths, new BulkMutation(Properties: changes.ToList()));
                }
                catch (NoteOperationException error)
                {
                    issue.Text = error.Message;
                    return;
                }
                var review = new StackPanel { Spacing = 8, MinWidth = 480 };
                dialog.Title = "Apply property changes?";
                review.Children.Add(BulkUi.Heading($"Updates {BulkUi.Plural(plan.ChangedNotes.Count, "note", "notes")}"));
                foreach (var path in plan.ChangedNotes)
                {
                    var (before, after) = plan.Text(path);
                    review.Children.Add(BulkUi.Difference(path + (plan.ChangedFields.TryGetValue(path, out var names) ? " — " + string.Join(", ", names) : string.Empty), before ?? string.Empty, after ?? string.Empty));
                }
                if (plan.Issues.Count > 0)
                {
                    review.Children.Add(BulkUi.Heading("Skipped"));
                    foreach (var skipped in plan.Issues) review.Children.Add(BulkUi.Caption(skipped.Path + ": " + skipped.Reason));
                }
                // The issue text moves from the edit step (an element has one parent).
                BulkUi.Adopt(review, issue);
                dialog.Content = BulkUi.Scroll(review, 520);
                dialog.PrimaryButtonText = plan.HasChanges ? "Apply changes" : string.Empty;
                dialog.CloseButtonText = plan.HasChanges ? "Cancel" : "Close";
                return;
            }
            var deferral = args.GetDeferral();
            try
            {
                var reviewed = plan;
                await Task.Run(() => BulkActions.Apply(root, reviewed));
                applied = reviewed;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
            {
                issue.Text = error.Message + " Close and review the change again.";
                args.Cancel = true;
                dialog.PrimaryButtonText = string.Empty;
            }
            finally
            {
                deferral.Complete();
            }
        };
        await dialog.ShowAsync();
        return applied;
    }
}
