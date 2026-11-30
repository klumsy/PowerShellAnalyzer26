using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class DebuggerToolView
{
    private async void OnCopyDebuggerDetailsKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.C or Key.Insert) || e.KeyModifiers is not (KeyModifiers.Control or KeyModifiers.Meta) ||
            sender is not Control { IsKeyboardFocusWithin: true, IsEffectivelyVisible: true })
        {
            return;
        }

        // Don't let the grid's default copy bypass the stopped snapshot and selection checks.
        e.Handled = true;
        if (GetCopyableCallStack() is not { } current ||
            GetSelectedCopyableFrame(current.Runspace, current.Stop) is not { } frame ||
            TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return;
        }

        if (ReferenceEquals(sender, CallStackList))
        {
            await clipboard.SetTextAsync(FormatFrameDetails(current.Stop, frame));
        }
        else if (!current.Runspace.IsApplyingDebuggerLocalProjection &&
            current.Runspace.SelectedDebuggerLocal is { } local &&
            ReferenceEquals(DebuggerLocalsList.SelectedItem, local) && current.Runspace.DebuggerLocalRows.Contains(local) &&
            frame.FrameInfo.Locals.Any(variable => ReferenceEquals(variable, local.VariableInfo)))
        {
            await clipboard.SetTextAsync(FormatLocalDetails(current.Stop, frame, local));
        }
    }

    private bool IsCurrentCallStackMenu() =>
        _callStackMenuSnapshot is { } opened && GetCopyableCallStack() is { } current &&
        ReferenceEquals(opened.Runspace, current.Runspace) && ReferenceEquals(opened.Stop, current.Stop);

    private async void OnCopyFrameDetailsClick(object? sender, RoutedEventArgs e)
    {
        if (!IsCurrentCallStackMenu() || _callStackMenuSnapshot is not { Frame: { } frame } opened ||
            !ReferenceEquals(frame, GetSelectedCopyableFrame(opened.Runspace, opened.Stop)) ||
            TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return;
        }

        await clipboard.SetTextAsync(FormatFrameDetails(opened.Stop, frame));
    }

    private DebuggerCallStackFrameViewModel? GetSelectedCopyableFrame(RunspaceTabViewModel runspace, DebugStopInfo stop) =>
        runspace.SelectedCallStackFrame is { } frame && ReferenceEquals(CallStackList.SelectedItem, frame) &&
        runspace.VisibleCallStackFrames.Contains(frame) && stop.CallStack.Any(item => item.Index == frame.Index) ? frame : null;

    private static string FormatLocalDetails(DebugStopInfo stop, DebuggerCallStackFrameViewModel frame, DebuggerVariableViewModel local)
    {
        var lines = new List<string> { $"Name: {local.Name}", $"Type: {local.TypeName}", $"Value: {local.DisplayValue}" };
        if (local.ChangeLabel is { } change)
        {
            lines.Add($"Change: {change}");
        }
        if (local.PreviousValueLabel is { } previous)
        {
            lines.Add($"{previous}: {local.PreviousDisplayValue}");
        }
        lines.Add(string.Empty);
        lines.Add(FormatFrameDetails(stop, frame));
        return string.Join(Environment.NewLine, lines);
    }

    private static string FormatFrameDetails(DebugStopInfo stop, DebuggerCallStackFrameViewModel frame)
    {
        var (function, path, line, column) = GetFrameLocation(stop, frame.FrameInfo);
        return string.Join(Environment.NewLine, $"Frame: #{frame.Index}", $"Function: {function}",
            string.IsNullOrEmpty(path) ? "Source: unavailable" : $"Source: {path}",
            line > 0 ? $"Line: {line}" : "Line: unavailable",
            column > 0 ? $"Column: {column}" : "Column: unavailable");
    }

    private static (string Function, string? Path, int Line, int Column) GetFrameLocation(DebugStopInfo stop, DebugCallStackFrameInfo frame)
    {
        var source = frame.Index == stop.ActiveFrameIndex ? DebuggerSourceLocation.FromStop(stop) : null;
        var function = string.IsNullOrWhiteSpace(frame.FunctionName) ? "<script>" : frame.FunctionName;
        return (function, source?.FilePath ?? frame.ScriptPath, source?.Line ?? frame.Line, source?.Column ?? frame.Column);
    }
}
