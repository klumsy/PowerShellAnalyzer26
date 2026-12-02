using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Rendering;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    internal async Task ShowStatementBreakpointAtCaretAsync()
    {
        if (DataContext is not DocumentTabViewModel document ||
            this.FindAncestorOfType<MainWindow>() is not { DataContext: MainWindowViewModel owner } window)
            return;
        if (owner.SelectedRunspace is not { IsBusy: false, IsDebuggerStopped: false } ||
            owner.CaptureSourceLineBreakpointTarget(document, Editor.TextArea.Caret.Line) is not { } captured)
        {
            owner.StatusText = "Finish debugging before setting a statement breakpoint.";
            return;
        }

        var offset = Editor.CaretOffset;
        var target = await owner.ResolveSourceStatementBreakpointTargetAsync(captured, offset);
        if (!ReferenceEquals(DataContext, document) || !IsActivePane || Editor.CaretOffset != offset ||
            !owner.IsCurrentSourceLineBreakpointTarget(captured)) return;
        if (target?.Statement is not { } position)
        {
            owner.StatusText = "Place the caret inside an executable assignment or pipeline to set a statement breakpoint.";
            return;
        }

        var row = owner.GetSourceLineBreakpoints(target.Runspace, document, target.Line)
            .FirstOrDefault(point => point.Column == position.Column && !point.IsTracepoint);
        if (row is { CanEditCondition: false })
        {
            owner.StatusText = "Use Breakpoints to manage the existing rule at this position.";
            return;
        }
        await window.ShowSourceLineRuleEditorAsync(owner, target, false, row?.NativeDefinition);
    }

    internal bool ShowLineBreakpointActionsAtCaret()
    {
        var caret = Editor.TextArea.Caret;
        var view = Editor.TextArea.TextView;
        var y = view.GetVisualPosition(caret.Position, VisualYPosition.TextBottom).Y - view.VerticalOffset;
        return ShowLineBreakpointActions(caret.Line, y);
    }

    private bool ShowLineBreakpointActions(int line, double y)
    {
        if (_markerMargin.ContextMenu is not null || !IsEffectivelyVisible ||
            DataContext is not DocumentTabViewModel document ||
            this.FindAncestorOfType<MainWindow>() is not { DataContext: MainWindowViewModel owner } window ||
            owner.CaptureSourceLineBreakpointTarget(document, line) is not { } target) return false;

        _markerMargin.ClearHover();
        var menu = new ContextMenu
        {
            Placement = PlacementMode.AnchorAndGravity,
            PlacementAnchor = PopupAnchor.BottomRight,
            PlacementGravity = PopupGravity.BottomRight,
            PlacementConstraintAdjustment = PopupPositionerConstraintAdjustment.FlipY | PopupPositionerConstraintAdjustment.SlideX |
                PopupPositionerConstraintAdjustment.SlideY,
            PlacementRect = new Rect(0, Math.Clamp(y, 0, _markerMargin.Bounds.Height), _markerMargin.Bounds.Width, 1)
        };
        var rows = owner.GetSourceLineBreakpoints(target.Runspace, document, line);
        var heading = new MenuItem { Header = $"Line {line}  /  {Clip(target.Runspace.Name, 26)}", IsEnabled = false };
        menu.Items.Add(heading);
        if (!rows.Any(point => point.Column == 0 && !point.IsTracepoint)) menu.Items.Add(Action("Add Stop Rule...", "SourceAddStopRule", false));
        if (!rows.Any(point => point.Column == 0 && point.IsTracepoint)) menu.Items.Add(Action("Add Tracepoint...", "SourceAddTracepoint", true));
        if (rows.Count > 0)
        {
            if (menu.Items.Count > 1) menu.Items.Add(new Separator());
            foreach (var point in rows)
            {
                var expected = point.NativeDefinition;
                var kind = point.IsTracepoint ? "Tracepoint" : "Stop";
                var state = point.State;
                var label = point.Column > 0 ? $"{kind} at column {point.Column}" : kind;
                var row = new MenuItem { Header = $"{label}  #{point.Id}  /  {state}", Name = $"SourceRule{point.Id}" };
                ToolTip.SetTip(row, string.IsNullOrEmpty(point.ActionLabel) ? null : point.ActionLabel);
                if (point.IsTracepoint ? point.CanEditTracepoint : point.CanEditCondition)
                    row.Items.Add(Action(point.IsTracepoint ? "Edit Tracepoint..." : "Edit Stop Rule...", "SourceEditRule", point.IsTracepoint, expected));
                row.Items.Add(Change(point.Enabled ? "Disable" : "Enable", "SourceToggleRule", expected,
                    point.Enabled ? BreakpointBatchChange.Disable : BreakpointBatchChange.Enable));
                row.Items.Add(Change("Remove", "SourceRemoveRule", expected, BreakpointBatchChange.Remove));
                menu.Items.Add(row);
            }
        }

        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_markerMargin.ContextMenu, menu)) _markerMargin.ClearValue(ContextMenuProperty);
        };
        _markerMargin.ContextMenu = menu;
        menu.Open(_markerMargin);
        return true;

        MenuItem Action(string caption, string name, bool isTrace, BreakpointInfo? expected = null)
        {
            var item = new MenuItem { Header = caption, Name = name };
            item.Click += (_, _) => Dispatcher.UIThread.Post(() =>
                _ = window.ShowSourceLineRuleEditorAsync(owner, target, isTrace, expected), DispatcherPriority.Input);
            return item;
        }

        MenuItem Change(string caption, string name, BreakpointInfo expected, BreakpointBatchChange change)
        {
            var item = new MenuItem { Header = caption, Name = name };
            item.Click += async (_, _) =>
            {
                if (await owner.ChangeSourceLineBreakpointAsync(target, expected, change) is { } error)
                    owner.StatusText = error;
            };
            return item;
        }

        static string Clip(string text, int width) => text.Length <= width ? text : text[..(width - 3)] + "...";
    }
}
