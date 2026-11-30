using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private static IReadOnlyList<(int Line, int Column)> ResolveOwnedScriptBreakpoints(OwnedDebugInvocation? invocation)
    {
        if (invocation is not { BreakpointLines.Count: > 0 })
        {
            return [];
        }

        var requested = invocation.BreakpointLines.ToHashSet();
        return FindExecutableStatementStarts(invocation.Request.ExpectedSavedFileText!)
            .Where(position => requested.Contains(position.StartLineNumber))
            .Select(position => (Line: position.StartLineNumber, Column: position.StartColumnNumber)).Distinct()
            .GroupBy(position => position.Line).Where(group => group.Count() == 1).Select(group => group.Single()).ToArray();
    }

    private void InstallOwnedScriptBreakpoints(OwnedDebugInvocation invocation, IReadOnlyList<(int Line, int Column)> locations)
    {
        // These IDs belong only to this invocation, never to the workbench or its persistence.
        foreach (var (line, column) in locations)
        {
            var point = _runspace.Debugger.SetLineBreakpoint(invocation.Request.SourcePath!, line, column, action: null);
            invocation.NativeBreakpoints.Add(point);
            if (!ReferenceEquals(_runspace.Debugger.GetBreakpoint(point.Id), point))
            {
                throw new DebugSourceVerificationException($"PowerShell could not bind the owned breakpoint at line {line}.");
            }
        }
    }

    private void ClearOwnedScriptBreakpoints(OwnedDebugInvocation invocation)
    {
        foreach (var point in invocation.NativeBreakpoints)
        {
            if (ReferenceEquals(_runspace.Debugger.GetBreakpoint(point.Id), point))
            {
                _runspace.Debugger.RemoveBreakpoint(point);
            }
        }
        invocation.NativeBreakpoints.Clear();
    }

    private static bool IsVerifiedOwnedBreakpoint(OwnedDebugInvocation invocation, DebugStopInfo stop, LineBreakpoint point)
    {
        // Match the innermost live user frame, not a caller or a fresh read of the current file.
        var frame = stop.CallStack.FirstOrDefault(frame => !frame.IsHostInfrastructure);
        return frame is not null && frame.Index == stop.ActiveFrameIndex &&
            SameCursorSourcePath(stop.ScriptPath, point.Script) && SameCursorSourcePath(frame.ScriptPath, point.Script) &&
            (stop.Line, stop.Column) == (point.Line, point.Column) && (frame.Line, frame.Column) == (point.Line, point.Column) &&
            string.Equals(frame.DataTips?.SourceText, invocation.Request.ExpectedSavedFileText, StringComparison.Ordinal);
    }
}
