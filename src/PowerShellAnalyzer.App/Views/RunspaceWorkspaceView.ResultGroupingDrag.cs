using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private ResultGroupDrag? _resultGroupDrag;

    private void ConfigureResultGroupDrag()
    {
        ResultsTreeGrid.AddHandler(PointerPressedEvent, OnResultGroupDragPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnResultGroupDragMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnResultGroupDragReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnResultGroupDragKeyDown, RoutingStrategies.Tunnel);
        PointerCaptureLost += OnResultGroupDragCaptureLost;
        ResultsTreeGrid.DetachedFromVisualTree += (_, _) => EndResultGroupDrag();
    }

    private void OnResultGroupDragPressed(object? sender, PointerPressedEventArgs e)
    {
        // Avalonia can capture the header's text rather than the header button.
        if (e.Pointer.Type != PointerType.Mouse || e.KeyModifiers != KeyModifiers.None ||
            e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
            e.Pointer.Captured is not Control initialCapture ||
            initialCapture.FindAncestorOfType<TreeDataGridColumnHeader>(includeSelf: true) is not
                { ColumnIndex: >= 0 and var index } header ||
            !IsGroupedColumnHeader(header) || _trackedRunspace is not { } owner ||
            !IsCurrentResultActionGrid(ResultsTreeGrid, owner) ||
            ResultsTreeGrid.Source is not { Columns: { } columns } source || index >= columns.Count ||
            !Equals(header.Header, columns[index].Header) || columns[index].Tag is not string column ||
            TopLevel.GetTopLevel(this) is not { } root ||
            header.GetVisualDescendants().OfType<Control>().Any(control =>
                control.Name == "PART_Resizer" && IsOver(control, e)))
        {
            return;
        }

        var key = column == ResultTableColumn.OutputClassKey ? RunspaceTabViewModel.TypeResultGrouping : column;
        var keys = owner.AuthoredResultGroupKeys;
        var alreadyGrouped = keys.Contains(key, StringComparer.Ordinal);
        var hasRoom = keys.Count < RunspaceTabViewModel.MaxResultGroupKeys;
        var canGroup = owner.ResultGroupingOptions.Contains(key);
        string[]? primary = canGroup && keys.FirstOrDefault() != key && (alreadyGrouped || hasRoom)
            ? [key, .. keys.Where(existing => existing != key)] : null;
        string[]? append = canGroup && !alreadyGrouped && hasRoom ? [.. keys, key] : null;
        if (primary is null && append is null && columns.Count <= 1)
        {
            return;
        }

        EndResultGroupDrag();
        _resultGroupDrag = new(e.Pointer, initialCapture, owner, owner.ResultHistory, source, root, keys,
            e.GetPosition(root), column, ResultTableColumn.Label(key), primary, append);
        initialCapture.PointerCaptureLost += OnResultGroupDragCaptureLost;
    }

    private void OnResultGroupDragMoved(object? sender, PointerEventArgs e)
    {
        if (_resultGroupDrag is not { } drag || !ReferenceEquals(e.Pointer, drag.Pointer))
        {
            return;
        }
        if (!IsCurrentResultGroupDrag(drag) || e.KeyModifiers != KeyModifiers.None ||
            !e.GetCurrentPoint(drag.Root).Properties.IsLeftButtonPressed)
        {
            EndResultGroupDrag();
            return;
        }

        if (!drag.IsDragging)
        {
            var delta = e.GetPosition(drag.Root) - drag.Origin;
            if (delta.X * delta.X + delta.Y * delta.Y < 36)
            {
                return;
            }

            // Transfer capture only after the threshold; normal header clicks keep their original route.
            CloseResultsFind(restoreFocus: false);
            drag.InitialCapture.PointerCaptureLost -= OnResultGroupDragCaptureLost;
            drag.IsDragging = true;
            drag.Pointer.Capture(this);
            if (!ReferenceEquals(drag.Pointer.Captured, this))
            {
                EndResultGroupDrag();
                return;
            }

            // The inline hint replaces hover tips; on X11 a tip can overlay the grid as a separate window.
            drag.ToolTipSuspension = SetValue(ToolTip.ServiceEnabledProperty, false, BindingPriority.Animation);
            foreach (var open in this.GetVisualDescendants().OfType<Control>().Where(ToolTip.GetIsOpen).ToArray())
            {
                open.SetCurrentValue(ToolTip.IsOpenProperty, false);
            }
        }
        e.Handled = true;
        UpdateResultGroupDropHint(drag, e);
    }

    private void OnResultGroupDragReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_resultGroupDrag is not { } drag || !ReferenceEquals(e.Pointer, drag.Pointer) ||
            e.InitialPressMouseButton != MouseButton.Left)
        {
            return;
        }
        var admitted = drag.IsDragging && IsCurrentResultGroupDrag(drag) && e.KeyModifiers == KeyModifiers.None;
        var keys = admitted ? GetResultGroupDropKeys(drag, e) : null;
        var column = admitted && keys is null ? GetResultColumnDrop(drag, e) : null;
        e.Handled |= drag.IsDragging;
        EndResultGroupDrag();
        if (keys is not null)
        {
            drag.Owner.SetResultGroupingKeys(keys);
        }
        else if (column is { } target && _viewModel is { } owner &&
            ReferenceEquals(drag.Source, ResultsTreeGrid.Source) && ReferenceEquals(drag.History, drag.Owner.ResultHistory))
        {
            owner.MoveGroupedResultColumn(drag.Owner, drag.Column, target.Anchor, target.After);
        }
    }

    private void OnResultGroupDragKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None } && _resultGroupDrag is { IsDragging: true })
        {
            EndResultGroupDrag();
            e.Handled = true;
        }
    }

    private void OnResultGroupDragCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_resultGroupDrag is { } drag && ReferenceEquals(e.Pointer, drag.Pointer) &&
            ReferenceEquals(e.Source, drag.IsDragging ? this : drag.InitialCapture))
        {
            EndResultGroupDrag();
        }
    }

    private bool IsCurrentResultGroupDrag(ResultGroupDrag drag) =>
        IsCurrentResultActionGrid(ResultsTreeGrid, drag.Owner) &&
        ReferenceEquals(drag.Owner.ResultHistory, drag.History) && ReferenceEquals(ResultsTreeGrid.Source, drag.Source) &&
        ReferenceEquals(drag.Owner.AuthoredResultGroupKeys, drag.OriginalKeys) && ReferenceEquals(TopLevel.GetTopLevel(this), drag.Root) &&
        ReferenceEquals(drag.Pointer.Captured, drag.IsDragging ? this : drag.InitialCapture);

    private string[]? GetResultGroupDropKeys(ResultGroupDrag drag, PointerEventArgs e) =>
        drag.PrimaryKeys is not null && IsOver(ResultGroupingComboBox, e) ? drag.PrimaryKeys :
        drag.AppendKeys is not null && IsOver(ResultGroupKeysButton, e) ? drag.AppendKeys : null;

    private static bool IsOver(Control control, PointerEventArgs e) =>
        control.IsEffectivelyVisible && control.IsEffectivelyEnabled &&
        new Rect(control.Bounds.Size).Contains(e.GetPosition(control));

    private ResultColumnDrop? GetResultColumnDrop(ResultGroupDrag drag, PointerEventArgs e)
    {
        if (ResultsTreeGrid.ColumnHeadersPresenter is not { } presenter ||
            presenter.FindAncestorOfType<ScrollViewer>() is not { } viewer || !IsOver(viewer, e))
        {
            return null;
        }

        foreach (var header in presenter.GetRealizedElements().OfType<TreeDataGridColumnHeader>())
        {
            var index = header.ColumnIndex;
            if (index < 0 || index >= drag.Source.Columns.Count || !IsOver(header, e) ||
                drag.Source.Columns[index].Tag is not string anchor || !Equals(header.Header, drag.Source.Columns[index].Header))
            {
                continue;
            }

            var after = e.GetPosition(header).X >= header.Bounds.Width / 2;
            return drag.Owner.CanMoveGroupedResultColumn(drag.Column, anchor, after) ? new(header, anchor, after) : null;
        }
        return null;
    }

    private void UpdateResultGroupDropHint(ResultGroupDrag drag, PointerEventArgs e)
    {
        var target = GetResultGroupDropKeys(drag, e);
        var column = target is null ? GetResultColumnDrop(drag, e) : null;
        SetColumnDropHint(drag, column);
        var primary = target is not null && ReferenceEquals(target, drag.PrimaryKeys);
        var append = target is not null && ReferenceEquals(target, drag.AppendKeys);
        ResultGroupingComboBox.Classes.Set("group-drop-ready", drag.PrimaryKeys is not null);
        ResultGroupingComboBox.Classes.Set("group-drop-target", primary);
        ResultGroupKeysButton.Classes.Set("group-drop-ready", drag.AppendKeys is not null);
        ResultGroupKeysButton.Classes.Set("group-drop-target", append);
        ResultGroupingDragHint.Text = column is { } drop
            ? $"Move {ResultTableColumn.Label(drag.Column)} {(drop.After ? "after" : "before")} {ResultTableColumn.Label(drop.Anchor)}"
            : primary ? $"Put {drag.Label} first" : append ? $"Add {drag.Label} as the next group" :
            drag.PrimaryKeys is null && drag.AppendKeys is null ? "Drop on a header to move the column" :
            "Drop on a header to move, or on Group to group";
        ResultsExplorerSummary.Opacity = 0;
        ResultGroupingDragHint.IsVisible = true;
    }

    private void EndResultGroupDrag()
    {
        if (_resultGroupDrag is not { } drag)
        {
            return;
        }
        _resultGroupDrag = null;
        drag.InitialCapture.PointerCaptureLost -= OnResultGroupDragCaptureLost;
        if (!drag.IsDragging)
        {
            return;
        }
        ResultGroupingComboBox.Classes.Remove("group-drop-ready");
        ResultGroupingComboBox.Classes.Remove("group-drop-target");
        ResultGroupKeysButton.Classes.Remove("group-drop-ready");
        ResultGroupKeysButton.Classes.Remove("group-drop-target");
        SetColumnDropHint(drag, null);
        ResultGroupingDragHint.IsVisible = false;
        ResultGroupingDragHint.Text = null;
        ResultsExplorerSummary.Opacity = 1;
        drag.ToolTipSuspension?.Dispose();
        if (ReferenceEquals(drag.Pointer.Captured, this))
        {
            drag.Pointer.Capture(null);
        }
    }

    private static void SetColumnDropHint(ResultGroupDrag drag, ResultColumnDrop? drop)
    {
        if (drag.ColumnDrop == drop)
        {
            return;
        }
        if (drag.ColumnDrop is { Header: { } header })
        {
            header.Classes.Remove("column-drop-before");
            header.Classes.Remove("column-drop-after");
        }
        drag.ColumnDrop = drop;
        if (drop is { } target)
        {
            target.Header.Classes.Add(target.After ? "column-drop-after" : "column-drop-before");
        }
    }

    private readonly record struct ResultColumnDrop(TreeDataGridColumnHeader Header, string Anchor, bool After);

    private sealed record ResultGroupDrag(IPointer Pointer, Control InitialCapture, RunspaceTabViewModel Owner,
        CancellationTokenSource History, ITreeDataGridSource Source, TopLevel Root, IReadOnlyList<string> OriginalKeys,
        Point Origin, string Column, string Label, string[]? PrimaryKeys, string[]? AppendKeys)
    {
        public bool IsDragging { get; set; }
        public IDisposable? ToolTipSuspension { get; set; }
        public ResultColumnDrop? ColumnDrop { get; set; }
    }
}
