using System.Management.Automation;
using System.Management.Automation.Language;
using System.Runtime.CompilerServices;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private readonly ConditionalWeakTable<ScriptBlock, string> _breakpointConditions = new();
    private readonly HashSet<int> _ownedLineBreakpoints = [];
    private readonly Dictionary<int, bool> _suppressedLineBreakpoints = [];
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

        return ReplaceLineBreakpoint(breakpoint, breakpoint.Script, breakpoint.Line, action, breakpoint.Enabled);
    }

    private bool ReplaceLineBreakpoint(LineBreakpoint breakpoint, string path, int line, ScriptBlock? action, bool enabled)
    {
        // Action and source position are immutable. Replace the sequence-point binding, not its identity.
        var debugger = _runspace.Debugger;
        var replacement = new LineBreakpoint(path, line, breakpoint.Column, action, breakpoint.Id);
        _replacingBreakpointId = breakpoint.Id;
        try
        {
            if (!debugger.RemoveBreakpoint(breakpoint))
            {
                return false;
            }

            try
            {
                debugger.SetBreakpoints([replacement]);
                if (!enabled)
                {
                    debugger.DisableBreakpoint(replacement);
                }
            }
            catch
            {
                debugger.RemoveBreakpoint(replacement);
                var restored = new LineBreakpoint(breakpoint.Script, breakpoint.Line, breakpoint.Column, breakpoint.Action, breakpoint.Id);
                debugger.SetBreakpoints([restored]);
                if (!breakpoint.Enabled)
                {
                    debugger.DisableBreakpoint(restored);
                }
                throw;
            }
        }
        finally
        {
            _replacingBreakpointId = null;
        }

        PublishLineBreakpoint(replacement);
        return true;
    }

    private void PublishLineBreakpoint(LineBreakpoint breakpoint)
    {
        var snapshot = ToLineBreakpointInfo(breakpoint);
        lock (_breakpointSync)
        {
            _breakpoints[snapshot.Id] = snapshot;
        }

        WriteEvent(_activeEventWriter, new BreakpointChangedEvent(snapshot, false, DateTimeOffset.UtcNow));
    }

    private void BindTrackedLineBreakpoints(string sourcePath, IReadOnlyList<LineBreakpointTarget> targets)
    {
        var debugger = _runspace.Debugger;
        foreach (var target in targets)
        {
            if (!_ownedLineBreakpoints.Contains(target.Id) || debugger.GetBreakpoint(target.Id) is not LineBreakpoint breakpoint)
            {
                continue;
            }

            var suppressed = _suppressedLineBreakpoints.TryGetValue(target.Id, out var desiredEnabled);
            if (target.Line is not { } line)
            {
                _suppressedLineBreakpoints[target.Id] = suppressed ? desiredEnabled : breakpoint.Enabled;
                HoldSuppressedLineBreakpoint(breakpoint);
                PublishLineBreakpoint(breakpoint);
            }
            else if (suppressed || line != breakpoint.Line || !SameBreakpointPath(sourcePath, breakpoint.Script))
            {
                try
                {
                    _suppressedLineBreakpoints.Remove(target.Id);
                    if (!ReplaceLineBreakpoint(breakpoint, sourcePath, line, breakpoint.Action, suppressed ? desiredEnabled : breakpoint.Enabled))
                    {
                        throw new InvalidOperationException($"Could not rebind breakpoint {target.Id}.");
                    }
                }
                catch
                {
                    if (suppressed)
                    {
                        _suppressedLineBreakpoints[target.Id] = desiredEnabled;
                    }
                    throw;
                }
            }
        }
    }

    private void HoldSuppressedLineBreakpoint(LineBreakpoint breakpoint)
    {
        if (!breakpoint.Enabled)
        {
            return;
        }
        _replacingBreakpointId = breakpoint.Id;
        try
        {
            _runspace.Debugger.DisableBreakpoint(breakpoint);
        }
        finally
        {
            _replacingBreakpointId = null;
        }
    }

    private IReadOnlyList<BreakpointInfo> CaptureTrackedLineBindings(IReadOnlyList<LineBreakpointTarget> targets) =>
        targets.Where(target => _ownedLineBreakpoints.Contains(target.Id))
            .Select(target => _runspace.Debugger.GetBreakpoint(target.Id))
            .OfType<LineBreakpoint>().Select(ToLineBreakpointInfo).ToArray();

    private void RestoreTrackedLineBindings(IReadOnlyList<BreakpointInfo> previousBindings)
    {
        foreach (var previous in previousBindings)
        {
            if (!_ownedLineBreakpoints.Contains(previous.Id) ||
                _runspace.Debugger.GetBreakpoint(previous.Id) is not LineBreakpoint native)
            {
                continue;
            }
            var current = ToLineBreakpointInfo(native);
            if (previous.IsBindingSuppressed)
            {
                _suppressedLineBreakpoints[native.Id] = current.Enabled;
            }
            else
            {
                _suppressedLineBreakpoints.Remove(native.Id);
            }

            var enabledOnDisk = !previous.IsBindingSuppressed && current.Enabled;
            if (previous.Line != native.Line || !SameBreakpointPath(previous.Path, native.Script) ||
                native.Enabled != enabledOnDisk)
            {
                ReplaceLineBreakpoint(native, previous.Path, previous.Line, native.Action, enabledOnDisk);
            }
            else if (previous.IsBindingSuppressed != current.IsBindingSuppressed)
            {
                PublishLineBreakpoint(native);
            }
        }
    }

    private bool SetBreakpointEnabled(int id, bool enabled)
    {
        var debugger = _runspace.Debugger;
        if (debugger.GetBreakpoint(id) is not { } breakpoint)
        {
            return false;
        }

        if (breakpoint is LineBreakpoint line && _suppressedLineBreakpoints.ContainsKey(id))
        {
            _suppressedLineBreakpoints[id] = enabled;
            PublishLineBreakpoint(line);
            return true;
        }

        return (enabled ? debugger.EnableBreakpoint(breakpoint) : debugger.DisableBreakpoint(breakpoint)) is not null;
    }

    private static bool SameBreakpointPath(string left, string right) =>
        string.Equals(left, right, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private string? GetBreakpointCondition(LineBreakpoint breakpoint) =>
        breakpoint.Action is { } action && _breakpointConditions.TryGetValue(action, out var condition) ? condition : null;

    private BreakpointInfo ToLineBreakpointInfo(LineBreakpoint breakpoint)
    {
        var condition = GetBreakpointCondition(breakpoint);
        var suppressed = _suppressedLineBreakpoints.TryGetValue(breakpoint.Id, out var desiredEnabled);
        return new BreakpointInfo(breakpoint.Id, breakpoint.Script ?? string.Empty, breakpoint.Line, breakpoint.Column,
            suppressed ? desiredEnabled : breakpoint.Enabled)
        {
            Condition = condition,
            HasCustomAction = breakpoint.Action is not null && condition is null,
            IsBindingSuppressed = suppressed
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
