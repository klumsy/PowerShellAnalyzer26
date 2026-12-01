using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;

namespace PowerShellAnalyzer.Tests;

public sealed class TreeDataGridColumnLayoutTests
{
    [Fact]
    public void BatchWidthsInvalidateOnceAfterAllActualWidthsAreCommitted()
    {
        var columns = new ColumnList<string> { new TextColumn<string, string>("Left", value => value),
            new TextColumn<string, string>("Right", value => value) };
        columns.ViewportChanged(new Rect(0, 0, 300, 160));
        var notifications = 0;
        columns.LayoutInvalidated += (_, _) =>
        {
            notifications++;
            Assert.Equal(168, columns[0].ActualWidth);
            Assert.Equal(126, columns[1].ActualWidth);
        };

        Assert.Throws<ArgumentOutOfRangeException>(() => columns.SetColumnWidths([(0, new(168)), (2, new(126))]));
        Assert.Equal(0, notifications);
        Assert.NotEqual(new GridLength(168), columns[0].Width);
        columns.SetColumnWidths([(0, new(168)), (1, new(126))]);
        columns.SetColumnWidths([(0, new(168)), (1, new(126))]);
        Assert.Equal(1, notifications);
    }

    [Theory]
    [InlineData(254, 98, false)]
    [InlineData(242, 96, false)]
    [InlineData(254, 98, true)]
    public void StarMeasureRedistributesUsingTheProposedConstrainedWidth(double viewportWidth, double expectedWidth, bool resize)
    {
        var columns = new ColumnList<string>();
        columns.Add(new HierarchicalExpanderColumn<string>(
            new TextColumn<string, string>("Type", value => value, new GridLength(1.45, GridUnitType.Star),
                new TextColumnOptions<string> { MinWidth = new GridLength(156) }),
            _ => Array.Empty<string>()));
        columns.Add(new TextColumn<string, string>("Name", value => value, new GridLength(1, GridUnitType.Star),
            new TextColumnOptions<string> { MinWidth = new GridLength(96) }));

        // A replacement column list receives the old presenter's viewport before its first layout.
        columns.ViewportChanged(new Rect(0, 0, resize ? 300 : viewportWidth, 160));
        columns.CellMeasured(0, -1, new Size(170, 22));
        columns.CellMeasured(1, -1, new Size(98, 22));
        columns.CommitActualWidths();
        if (resize)
        {
            Assert.True(columns[0].ActualWidth > 156);
            columns.ViewportChanged(new Rect(0, 0, viewportWidth, 160));
        }

        Assert.Equal(156, columns[0].ActualWidth, precision: 5);
        Assert.Equal(expectedWidth, columns[1].ActualWidth, precision: 5);
    }
}
