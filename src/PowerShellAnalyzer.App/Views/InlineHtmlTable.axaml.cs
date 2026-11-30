using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class InlineHtmlTable : UserControl
{
    public InlineHtmlTable()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => DisplayTable(DataContext as HtmlTableBlockViewModel);
    }

    private void DisplayTable(HtmlTableBlockViewModel? table)
    {
        TableGrid.ItemsSource = null;
        TableGrid.Columns.Clear();
        if (table is null)
        {
            return;
        }

        TableGrid.HeadersVisibility = table.Headers.Count == 0 ? DataGridHeadersVisibility.None : DataGridHeadersVisibility.Column;
        var columnCount = Math.Max(table.Headers.Count, table.Rows.Max(static row => (int?)row.Cells.Count) ?? 0);
        for (var index = 0; index < columnCount; index++)
        {
            var column = index;
            var heading = table.Headers.ElementAtOrDefault(column);
            var header = new TextBlock { Text = heading, TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTip.SetTip(header, heading);
            TableGrid.Columns.Add(new DataGridTemplateColumn
            {
                Header = header,
                Width = DataGridLength.Auto,
                MinWidth = 55,
                MaxWidth = 320,
                CellTemplate = new FuncDataTemplate<HtmlTableRowViewModel>((row, _) =>
                {
                    var text = row?.Cells.ElementAtOrDefault(column) ?? string.Empty;
                    var cell = new TextBlock
                    {
                        Text = text, Margin = new Thickness(8, 0), TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                    };
                    ToolTip.SetTip(cell, text);
                    return cell;
                })
            });
        }
        TableGrid.ItemsSource = table.Rows;
    }
}
