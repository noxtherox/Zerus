using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>Read-only grid for a pipe table; clicking it edits the source.</summary>
internal static class TableView
{
    public static FrameworkElement Create(string source)
    {
        var rows = source.Split('\n')
            .Where((_, index) => index != 1)
            .Select(Cells)
            .ToList();
        var columns = rows.Count == 0 ? 0 : rows.Max(row => row.Count);
        var grid = new Grid { ColumnSpacing = 0, RowSpacing = 0, HorizontalAlignment = HorizontalAlignment.Left };
        for (var column = 0; column < columns; column++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }
        for (var row = 0; row < rows.Count; row++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var column = 0; column < columns; column++)
            {
                var text = column < rows[row].Count ? rows[row][column] : string.Empty;
                var cell = new Border
                {
                    BorderBrush = BlockRow.Brush("DividerStrokeColorDefaultBrush"),
                    BorderThickness = new Thickness(0, 0, column < columns - 1 ? 1 : 0, row < rows.Count - 1 ? 1 : 0),
                    Padding = new Thickness(10, 6, 10, 6),
                    Child = new TextBlock
                    {
                        Text = string.Concat(InlineMarkdown.Parse(text).Select(run => run.Text)),
                        FontSize = BlockRow.BodySize - 1,
                        FontWeight = row == 0 ? FontWeights.SemiBold : FontWeights.Normal,
                        TextWrapping = TextWrapping.Wrap,
                        MaxWidth = 320,
                    },
                };
                Grid.SetRow(cell, row);
                Grid.SetColumn(cell, column);
                grid.Children.Add(cell);
            }
        }
        return grid;
    }

    private static List<string> Cells(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.StartsWith('|')) trimmed = trimmed[1..];
        if (trimmed.EndsWith('|') && !trimmed.EndsWith("\\|", StringComparison.Ordinal)) trimmed = trimmed[..^1];
        var cells = new List<string>();
        var current = new System.Text.StringBuilder();
        for (var i = 0; i < trimmed.Length; i++)
        {
            if (trimmed[i] == '\\' && i + 1 < trimmed.Length && trimmed[i + 1] == '|')
            {
                current.Append('|');
                i++;
            }
            else if (trimmed[i] == '|')
            {
                cells.Add(current.ToString().Trim());
                current.Clear();
            }
            else
            {
                current.Append(trimmed[i]);
            }
        }
        cells.Add(current.ToString().Trim());
        return cells;
    }
}
