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

    public Task<BreakpointInfo> AddNamedBreakpointAsync(
        BreakpointKind kind,
        string target,
        VariableBreakpointAccess access = VariableBreakpointAccess.Write,
        string? sourcePath = null,
        CancellationToken cancellationToken = default)
    {
        if (kind is not (BreakpointKind.Command or BreakpointKind.Variable))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), "Choose a command or variable breakpoint.");
        }

        var nativeAccess = access switch
        {
            VariableBreakpointAccess.Write => VariableAccessMode.Write,
            VariableBreakpointAccess.Read => VariableAccessMode.Read,
            VariableBreakpointAccess.ReadWrite => VariableAccessMode.ReadWrite,
            _ => throw new ArgumentOutOfRangeException(nameof(access))
        };
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        target = target.Trim();
        var path = string.IsNullOrWhiteSpace(sourcePath) ? null : Path.GetFullPath(sourcePath);

        return RunBreakpointOperationAsync(() =>
        {
            var debugger = _runspace.Debugger;
            if (kind == BreakpointKind.Variable)
            {
                return ToBreakpointInfo(debugger.SetVariableBreakpoint(
                    NormalizeVariableBreakpointTarget(target), nativeAccess, action: null, path));
            }

            if (target.Any(char.IsControl))
            {
                throw new ArgumentException("Enter a command name or wildcard pattern.", nameof(target));
            }

            try
            {
                // WildcardPattern normally parses on first match, after the breakpoint is registered.
                _ = new WildcardPattern(target, WildcardOptions.IgnoreCase).IsMatch(string.Empty);
            }
            catch (WildcardPatternException exception)
            {
                throw new ArgumentException(exception.Message, nameof(target), exception);
            }

            return ToBreakpointInfo(debugger.SetCommandBreakpoint(target, action: null, path));
        }, cancellationToken);
    }

    private static string NormalizeVariableBreakpointTarget(string target)
    {
        var reference = target.StartsWith('$') ? target : "$" + target;
        Parser.ParseInput(reference, out var tokens, out var errors);
        if (errors.Length == 0 &&
            tokens is [VariableToken variable, { Kind: TokenKind.EndOfInput }] &&
            variable.Extent.Text == reference &&
            variable.VariablePath is { IsUnqualified: true, UserPath: { Length: > 0 } name } &&
            !string.IsNullOrWhiteSpace(name) && !name.Any(char.IsControl))
        {
            return name;
        }

        throw new ArgumentException("Enter a single unqualified PowerShell variable name.", nameof(target));
    }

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
        condition = string.IsNullOrWhiteSpace(condition) ? null : condition.Trim();
        if (GetTracepointRegistration(breakpoint) is not null)
        {
            if (condition is null)
            {
                return true;
            }

            throw new InvalidOperationException("Clear the tracepoint before adding a condition.");
        }

        if (breakpoint.Action is not null && previousCondition is null)
        {
            throw new InvalidOperationException("This breakpoint has a custom PowerShell action. Edit it in PowerShell.");
        }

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
            _breakpoints[snapshot.Id] = (snapshot, breakpoint);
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
        var tracepoint = GetTracepointRegistration(breakpoint)?.Info;
        var suppressed = _suppressedLineBreakpoints.TryGetValue(breakpoint.Id, out var desiredEnabled);
        return new BreakpointInfo(breakpoint.Id, breakpoint.Script ?? string.Empty, breakpoint.Line, breakpoint.Column,
            suppressed ? desiredEnabled : breakpoint.Enabled)
        {
            Condition = condition,
            Tracepoint = tracepoint,
            HasCustomAction = breakpoint.Action is not null && condition is null && tracepoint is null,
            IsBindingSuppressed = suppressed,
            HitCount = breakpoint.HitCount
        };
    }

    private BreakpointInfo ToBreakpointInfo(Breakpoint breakpoint)
    {
        if (breakpoint is LineBreakpoint line)
        {
            return ToLineBreakpointInfo(line);
        }

        var snapshot = new BreakpointInfo(breakpoint.Id, breakpoint.Script ?? string.Empty, 0, 0, breakpoint.Enabled)
        {
            HasCustomAction = breakpoint.Action is not null,
            HitCount = breakpoint.HitCount
        };
        return breakpoint switch
        {
            CommandBreakpoint command => snapshot with { Kind = BreakpointKind.Command, Target = command.Command },
            VariableBreakpoint variable => snapshot with
            {
                Kind = BreakpointKind.Variable,
                Target = variable.Variable,
                Access = variable.AccessMode switch
                {
                    VariableAccessMode.Write => VariableBreakpointAccess.Write,
                    VariableAccessMode.Read => VariableBreakpointAccess.Read,
                    VariableAccessMode.ReadWrite => VariableBreakpointAccess.ReadWrite,
                    _ => null
                }
            },
            _ => throw new NotSupportedException($"Unexpected PowerShell breakpoint type: {breakpoint.GetType().Name}.")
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
