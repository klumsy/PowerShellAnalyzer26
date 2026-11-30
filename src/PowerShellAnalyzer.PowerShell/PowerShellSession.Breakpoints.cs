using System.Management.Automation;
using System.Management.Automation.Language;
using System.Runtime.CompilerServices;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private readonly ConditionalWeakTable<ScriptBlock, string> _breakpointConditions = new();
    private int? _replacingBreakpointId;

    public Task<bool> SetLineBreakpointConditionAsync(
        int breakpointId, string? condition, CancellationToken cancellationToken = default) =>
        RunBreakpointOperationAsync(() => SetLineBreakpointCondition(breakpointId, condition), cancellationToken);

    private bool SetLineBreakpointCondition(int breakpointId, string? condition)
    {
        var debugger = _runspace.Debugger;
        if (debugger.GetBreakpoint(breakpointId) is not LineBreakpoint breakpoint)
        {
            return false;
        }

        var previousCondition = GetBreakpointCondition(breakpoint);
        if (breakpoint.Action is not null && previousCondition is null)
        {
            throw new InvalidOperationException("This breakpoint has a custom PowerShell action. Edit it in PowerShell.");
        }

        condition = string.IsNullOrWhiteSpace(condition) ? null : condition.Trim();
        if (string.Equals(previousCondition, condition, StringComparison.Ordinal))
        {
            return true;
        }

        var action = condition is null ? null : CreateConditionAction(condition);
        if (action is not null)
        {
            _breakpointConditions.Add(action, condition!);
        }

        // Action is immutable. Remove the old sequence-point binding before registering the replacement with the same ID.
        var replacement = new LineBreakpoint(breakpoint.Script, breakpoint.Line, breakpoint.Column, action, breakpoint.Id);
        _replacingBreakpointId = breakpoint.Id;
        try
        {
            if (!debugger.RemoveBreakpoint(breakpoint))
            {
                return false;
            }

            debugger.SetBreakpoints([replacement]);
            if (!breakpoint.Enabled)
            {
                debugger.DisableBreakpoint(replacement);
            }
        }
        finally
        {
            _replacingBreakpointId = null;
        }

        var snapshot = ToLineBreakpointInfo(replacement);
        lock (_breakpointSync)
        {
            _breakpoints[snapshot.Id] = snapshot;
        }

        WriteEvent(_activeEventWriter, new BreakpointChangedEvent(snapshot, false, DateTimeOffset.UtcNow));
        return true;
    }

    private string? GetBreakpointCondition(LineBreakpoint breakpoint) =>
        breakpoint.Action is { } action && _breakpointConditions.TryGetValue(action, out var condition) ? condition : null;

    private BreakpointInfo ToLineBreakpointInfo(LineBreakpoint breakpoint)
    {
        var condition = GetBreakpointCondition(breakpoint);
        return new BreakpointInfo(breakpoint.Id, breakpoint.Script ?? string.Empty, breakpoint.Line, breakpoint.Column, breakpoint.Enabled)
        {
            Condition = condition,
            HasCustomAction = breakpoint.Action is not null && condition is null
        };
    }

    private static ScriptBlock CreateConditionAction(string condition)
    {
        var expression = Parser.ParseInput(condition, out _, out var errors);
        if (errors.Length > 0)
        {
            throw new InvalidOperationException(errors[0].Message);
        }

        if (expression is not { ParamBlock: null, BeginBlock: null, ProcessBlock: null, CleanBlock: null,
                EndBlock: { Unnamed: true, Statements: [PipelineAst { PipelineElements: [CommandExpressionAst { Redirections.Count: 0 }] }] } })
        {
            throw new InvalidOperationException("Enter a single PowerShell expression, such as $item -eq 3.");
        }

        // The engine action can see variables at the hit location and suspends execution only on `break`.
        var action = Parser.ParseInput($"if (\n{condition}\n) {{ break }}", out _, out errors);
        if (errors.Length > 0)
        {
            throw new InvalidOperationException(errors[0].Message);
        }

        return action.GetScriptBlock();
    }
}
