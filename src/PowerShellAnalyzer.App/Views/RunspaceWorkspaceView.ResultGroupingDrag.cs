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
        if (!owner.ResultGroupingOptions.Contains(key))
        {
            return;
        }

        var keys = owner.AuthoredResultGroupKeys;
        var alreadyGrouped = keys.Contains(key, StringComparer.Ordinal);
        var hasRoom = keys.Count < RunspaceTabViewModel.MaxResultGroupKeys;
        string[]? primary = keys.FirstOrDefault() != key && (alreadyGrouped || hasRoom)
            ? [key, .. keys.Where(existing => existing != key)] : null;
        string[]? append = !alreadyGrouped && hasRoom ? [.. keys, key] : null;
        if (primary is null && append is null)
        {
            return;
        }

        EndResultGroupDrag();
        _resultGroupDrag = new(e.Pointer, initialCapture, owner, owner.ResultHistory, source, root, keys,
            e.GetPosition(root), ResultTableColumn.Label(key), primary, append);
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
        var keys = drag.IsDragging && IsCurrentResultGroupDrag(drag) && e.KeyModifiers == KeyModifiers.None
            ? GetResultGroupDropKeys(drag, e) : null;
        e.Handled |= drag.IsDragging;
        EndResultGroupDrag();
        if (keys is not null)
        {
            drag.Owner.SetResultGroupingKeys(keys);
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

    private void UpdateResultGroupDropHint(ResultGroupDrag drag, PointerEventArgs e)
    {
        var target = GetResultGroupDropKeys(drag, e);
        var primary = target is not null && ReferenceEquals(target, drag.PrimaryKeys);
        var append = target is not null && ReferenceEquals(target, drag.AppendKeys);
        ResultGroupingComboBox.Classes.Set("group-drop-ready", drag.PrimaryKeys is not null);
        ResultGroupingComboBox.Classes.Set("group-drop-target", primary);
        ResultGroupKeysButton.Classes.Set("group-drop-ready", drag.AppendKeys is not null);
        ResultGroupKeysButton.Classes.Set("group-drop-target", append);
        ResultGroupingDragHint.Text = primary ? $"Put {drag.Label} first" : append ? $"Add {drag.Label} as the next group" :
            drag.PrimaryKeys is null ? "Drop on Group keys to add a level" :
            drag.AppendKeys is null ? "Drop on Group to make it first" : "Drop on Group or Group keys";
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
        ResultGroupingDragHint.IsVisible = false;
        ResultGroupingDragHint.Text = null;
        ResultsExplorerSummary.Opacity = 1;
        drag.ToolTipSuspension?.Dispose();
        if (ReferenceEquals(drag.Pointer.Captured, this))
        {
            drag.Pointer.Capture(null);
        }
    }

    private sealed record ResultGroupDrag(IPointer Pointer, Control InitialCapture, RunspaceTabViewModel Owner,
        CancellationTokenSource History, ITreeDataGridSource Source, TopLevel Root, IReadOnlyList<string> OriginalKeys,
        Point Origin, string Label, string[]? PrimaryKeys, string[]? AppendKeys)
    {
        public bool IsDragging { get; set; }
        public IDisposable? ToolTipSuspension { get; set; }
    }
}
