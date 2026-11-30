using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data.Converters;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public sealed class ResultHierarchyCellsPresenter : TreeDataGridCellsPresenter
{
    private const int DepthLabelStart = 14;

    // Keep the first three 7-DIP steps. Spend the rest of the existing 35-DIP
    // budget on smaller steps, then show depth explicitly for unbounded branches.
    public static IValueConverter BranchIndent { get; } = new FuncValueConverter<int, Thickness>(
        depth => new Thickness(7 * Math.Min(depth, 3) + (depth >= 4 ? 3 : 0) + (depth >= 5 ? 2 : 0) +
            Math.Clamp(depth - 5, 0, DepthLabelStart - 5), 0, 0, 0));

    public static IValueConverter BranchDepthLabel { get; } = new FuncValueConverter<int, string>(
        depth => depth >= DepthLabelStart ? depth.ToString(CultureInfo.InvariantCulture) : string.Empty);

    private bool HasSpanningValue => Rows is { } rows && RowIndex >= 0 && RowIndex < rows.Count &&
        rows[RowIndex].Model is HierarchicalResultNodeViewModel { UsesSpanningLayout: true };

    // Three fixed column slots keep the same extent as the header and keep the
    // spanning cell realized even when only its trailing portion is in view.
    protected override bool RealizeAllElements => true;

    protected override Size MeasureElement(int index, Control element, Size availableSize)
    {
        if (index != 1 || !HasSpanningValue)
        {
            return base.MeasureElement(index, element, availableSize);
        }

        element.Measure(availableSize);
        // A dictionary value must not influence the natural width of list rows' Class column.
        return Columns!.CellMeasured(index, RowIndex, element.DesiredSize.WithWidth(0));
    }

    protected override Size GetFinalConstraint(Control element, int index, Size availableSize)
    {
        var constraint = base.GetFinalConstraint(element, index, availableSize);
        if (!HasSpanningValue)
        {
            return constraint;
        }

        return index switch
        {
            1 => constraint.WithWidth(constraint.Width + TrailingColumnWidth),
            2 => constraint.WithWidth(0),
            _ => constraint,
        };
    }

    protected override Rect ArrangeElement(int index, Control element, Rect rect)
    {
        var spans = HasSpanningValue;
        var covered = spans && index == 2;
        element.Focusable = !covered;
        element.IsHitTestVisible = !covered;
        if (!spans || index == 0)
        {
            return base.ArrangeElement(index, element, rect);
        }

        var width = covered ? 0 : rect.Width + TrailingColumnWidth;
        element.Arrange(new Rect(rect.X, rect.Y, width, rect.Height));
        // Keep the presenter's slot offsets and scroll extent on the shared column layout.
        return rect;
    }

    private double TrailingColumnWidth => Columns![2].ActualWidth is var width && double.IsFinite(width) ? width : 0;
}
