using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Data.Converters;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    public static readonly StyledProperty<ResultHierarchyRowShape> HierarchyViewportShapeProperty =
        AvaloniaProperty.Register<RunspaceWorkspaceView, ResultHierarchyRowShape>(
            nameof(HierarchyViewportShape), ResultHierarchyRowShape.Sequence);

    public static IMultiValueConverter HierarchyViewportCaption { get; } =
        new FuncMultiValueConverter<object?, string>(values => GetHierarchyCaption(values, accessible: false));

    public static IMultiValueConverter HierarchyViewportAccessibleCaption { get; } =
        new FuncMultiValueConverter<object?, string>(values => GetHierarchyCaption(values, accessible: true));

    private bool _hierarchyViewportUpdateQueued;

    public ResultHierarchyRowShape HierarchyViewportShape
    {
        get => GetValue(HierarchyViewportShapeProperty);
        private set => SetValue(HierarchyViewportShapeProperty, value);
    }

    private void ConfigureHierarchyViewportHeadings()
    {
        var grid = HierarchicalResultsTreeGrid;
        grid.LayoutUpdated += (_, _) => QueueHierarchyViewportUpdate();
        grid.AddHandler(ScrollViewer.ScrollChangedEvent, (_, e) =>
        {
            if (ReferenceEquals(e.Source, grid.Scroll))
            {
                QueueHierarchyViewportUpdate();
            }
        });
    }

    private void QueueHierarchyViewportUpdate()
    {
        if (_hierarchyViewportUpdateQueued ||
            (!HierarchicalResultsTreeGrid.IsEffectivelyVisible && HierarchyViewportShape == ResultHierarchyRowShape.Sequence))
        {
            return;
        }

        _hierarchyViewportUpdateQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _hierarchyViewportUpdateQueued = false;
            var shape = GetHierarchyViewportShape();
            if (HierarchyViewportShape != shape)
            {
                HierarchyViewportShape = shape;
            }
        }, DispatcherPriority.Loaded);
    }

    private ResultHierarchyRowShape GetHierarchyViewportShape()
    {
        var grid = HierarchicalResultsTreeGrid;
        if (_trackedRunspace is not { ShowHierarchicalResults: true, HierarchicalResultsTreeSource: { } source } ||
            !ReferenceEquals(grid.Source, source) || !grid.IsAttachedToVisualTree() || !grid.IsEffectivelyVisible ||
            grid.Rows is not { } rows || grid.RowsPresenter is not { } presenter ||
            presenter.FindAncestorOfType<ScrollContentPresenter>() is not { Bounds.Height: > 0 } viewport)
        {
            return ResultHierarchyRowShape.Sequence;
        }

        // Realized rows can extend past the viewport or still refer to a result retired by a rerun.
        var top = double.PositiveInfinity;
        var shape = ResultHierarchyRowShape.Sequence;
        foreach (var control in presenter.GetRealizedElements())
        {
            if (control is not TreeDataGridRow { IsEffectivelyVisible: true, RowIndex: >= 0, Bounds.Height: > 0,
                    Model: HierarchicalResultNodeViewModel { IsPlaceholder: false } node } row ||
                row.RowIndex >= rows.Count || !ReferenceEquals(row.Rows, rows) || !ReferenceEquals(rows[row.RowIndex].Model, node) ||
                row.TranslatePoint(default, viewport) is not { Y: var y } || y >= top ||
                y >= viewport.Bounds.Height || y + row.Bounds.Height <= 0)
            {
                continue;
            }

            top = y;
            // Continuations have the shape of their branch, independent of the selected row.
            shape = node.Shape;
        }

        return shape;
    }

    private static string GetHierarchyCaption(IReadOnlyList<object?> values, bool accessible) =>
        values switch
        {
            ["Index", ResultHierarchyRowShape.Dictionary] => "Key",
            ["Class", ResultHierarchyRowShape.Dictionary] => "Value",
            ["Contents", ResultHierarchyRowShape.Dictionary] => accessible ? "Value (continued)" : string.Empty,
            ["Index", ResultHierarchyRowShape.Properties] => "Property",
            [string heading, _] => heading,
            _ => string.Empty
        };
}
