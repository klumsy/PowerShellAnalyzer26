using System.Globalization;
using System.Management.Automation;
using System.Management.Automation.Language;
using System.Runtime.CompilerServices;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private sealed record LineBreakpointPolicy(string? Condition, BreakpointHitFilter? HitFilter);

    private readonly ConditionalWeakTable<ScriptBlock, LineBreakpointPolicy> _breakpointPolicies = new();
    private bool _registeringWorkspaceBreakpoint;
    private Breakpoint? _pendingWorkspaceBreakpoint;
    private int? _replacingBreakpointId;

    public Task<BreakpointInfo> AddNamedBreakpointAsync(
        BreakpointKind kind,
        string target,
        VariableBreakpointAccess access = VariableBreakpointAccess.Write,
        string? sourcePath = null,
        CancellationToken cancellationToken = default) =>
        RunBreakpointOperationAsync(PrepareNamedBreakpoint(kind, target, access, sourcePath), cancellationToken);

    public Task<BreakpointInfo?> TryAddNamedBreakpointAsync(BreakpointKind kind, string target, VariableBreakpointAccess access,
        string? sourcePath, BreakpointEditContext context, CancellationToken cancellationToken = default) =>
        TryEditBreakpointAsync<BreakpointInfo?>(() => PrepareNamedBreakpoint(kind, target, access, sourcePath)(), context, cancellationToken);

    private Func<BreakpointInfo> PrepareNamedBreakpoint(BreakpointKind kind, string target, VariableBreakpointAccess access,
        string? sourcePath)
    {
        if (kind is not (BreakpointKind.Command or BreakpointKind.Variable))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), "Choose a command or variable breakpoint.");
        }

        var nativeAccess = ToNativeVariableAccess(access);
        var path = string.IsNullOrWhiteSpace(sourcePath) ? null : Path.GetFullPath(sourcePath);

        return () =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(target);
            var name = kind == BreakpointKind.Variable
                ? NormalizeVariableBreakpointTarget(target.Trim())
                : ValidateCommandBreakpointTarget(target.Trim());
            return RegisterOwnedNamedBreakpoint(kind, name, nativeAccess, path, enabled: true);
        };
    }

    private BreakpointInfo RegisterOwnedNamedBreakpoint(
        BreakpointKind kind, string name, VariableAccessMode access, string? path, bool enabled) =>
        RegisterWorkspaceBreakpoint(() => kind == BreakpointKind.Variable
            ? _runspace.Debugger.SetVariableBreakpoint(name, access, action: null, path)
            : _runspace.Debugger.SetCommandBreakpoint(name, action: null, path), enabled);

    private static VariableAccessMode ToNativeVariableAccess(VariableBreakpointAccess access) => access switch
    {
        VariableBreakpointAccess.Write => VariableAccessMode.Write,
        VariableBreakpointAccess.Read => VariableAccessMode.Read,
        VariableBreakpointAccess.ReadWrite => VariableAccessMode.ReadWrite,
        _ => throw new ArgumentOutOfRangeException(nameof(access))
    };

    private static string ValidateCommandBreakpointTarget(string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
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

        return target;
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
        RunBreakpointOperationAsync(() => _runspace.Debugger.GetBreakpoint(breakpointId) is LineBreakpoint breakpoint &&
            SetLineBreakpointPolicy(breakpoint, condition, GetBreakpointPolicy(breakpoint)?.HitFilter), cancellationToken);

    public Task<bool> SetLineBreakpointPolicyAsync(int breakpointId, string? condition, BreakpointHitFilter? hitFilter,
        CancellationToken cancellationToken = default) =>
        RunBreakpointOperationAsync(() => SetLineBreakpointPolicy(breakpointId, condition, hitFilter), cancellationToken);

    public Task<bool> TrySetLineBreakpointPolicyAsync(int breakpointId, string? condition, BreakpointHitFilter? hitFilter,
        BreakpointEditContext context, CancellationToken cancellationToken = default) =>
        TryEditBreakpointAsync(() => SetLineBreakpointPolicy(breakpointId, condition, hitFilter), context, cancellationToken);

    private bool SetLineBreakpointPolicy(int breakpointId, string? condition, BreakpointHitFilter? hitFilter) =>
        _runspace.Debugger.GetBreakpoint(breakpointId) is LineBreakpoint breakpoint &&
        SetLineBreakpointPolicy(breakpoint, condition, hitFilter);

    private bool SetLineBreakpointPolicy(LineBreakpoint breakpoint, string? condition, BreakpointHitFilter? hitFilter)
    {
        if (hitFilter is { IsValid: false })
        {
            throw new ArgumentException("Enter a positive whole number for the breakpoint hit filter.", nameof(hitFilter));
        }

        var previous = GetBreakpointPolicy(breakpoint);
        condition = string.IsNullOrWhiteSpace(condition) ? null : condition.Trim();
        var policy = condition is null && hitFilter is null ? null : new LineBreakpointPolicy(condition, hitFilter);
        if (GetTracepointRegistration(breakpoint) is not null)
        {
            if (policy is null)
            {
                return true;
            }

            throw new InvalidOperationException("Clear the tracepoint before adding a condition or hit filter.");
        }

        if (breakpoint.Action is not null && previous is null)
        {
            throw new InvalidOperationException("This breakpoint has a custom PowerShell action. Edit it in PowerShell.");
        }

        if (previous == policy)
        {
            return true;
        }

        var action = policy is null ? null : CreateBreakpointPolicyAction(policy);
        return ReplaceLineBreakpoint(breakpoint, breakpoint.Script, breakpoint.Line, action);
    }

    private bool ReplaceLineBreakpoint(LineBreakpoint breakpoint, string path, int line, ScriptBlock? action,
        bool? suppressBinding = null) =>
        ReplaceNativeBreakpoint(breakpoint, new LineBreakpoint(path, line, breakpoint.Column, action, breakpoint.Id),
            () => new LineBreakpoint(breakpoint.Script, breakpoint.Line, breakpoint.Column, breakpoint.Action, breakpoint.Id), suppressBinding);

    private bool ReplaceNativeBreakpoint(Breakpoint breakpoint, Breakpoint replacement, Func<Breakpoint> restore,
        bool? suppressBinding = null)
    {
        // Action and source position are immutable. Replace the native binding, not its identity.
        var debugger = _runspace.Debugger;
        var previous = GetWorkspaceBreakpointState(breakpoint);
        var next = previous is null ? null : previous with
        {
            Native = replacement,
            IsBindingSuppressed = suppressBinding ?? previous.IsBindingSuppressed
        };
        var wasEnabled = breakpoint.Enabled;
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
                SetNativeBreakpointEnabled(replacement, next?.IsEffectivelyEnabled(WorkspaceBreakpointsMuted) ?? wasEnabled);
                if (next is not null)
                {
                    _workspaceBreakpoints[replacement.Id] = next;
                }
            }
            catch
            {
                debugger.RemoveBreakpoint(replacement);
                var restored = restore();
                debugger.SetBreakpoints([restored]);
                SetNativeBreakpointEnabled(restored, wasEnabled);
                if (previous is not null)
                {
                    _workspaceBreakpoints[restored.Id] = previous with { Native = restored };
                }
                throw;
            }
        }
        finally
        {
            _replacingBreakpointId = null;
        }

        PublishBreakpoint(replacement);
        return true;
    }

    public Task<IReadOnlyList<int>?> TryRelocateWorkspaceBreakpointsAsync(IReadOnlyList<WorkspaceBreakpointRelocation> relocations,
        BreakpointEditContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(relocations);
        cancellationToken.ThrowIfCancellationRequested();
        if (context is not BreakpointEditAdmission { StopId: null })
        {
            return Task.FromResult<IReadOnlyList<int>?>(null);
        }

        var requests = relocations.ToArray();
        return TryEditBreakpointAsync<IReadOnlyList<int>?>(() =>
        {
            var moved = new List<int>();
            foreach (var request in requests)
            {
                if (!Path.IsPathFullyQualified(request.DestinationPath) || !Path.IsPathFullyQualified(request.SourcePath) ||
                    _runspace.Debugger.GetBreakpoint(request.Id) is not { } point ||
                    !SameBreakpointPath(point.Script, request.SourcePath) || GetWorkspaceBreakpointState(point) is null ||
                    ToBreakpointInfo(point).HasCustomAction)
                {
                    continue;
                }

                var accepted = point switch
                {
                    LineBreakpoint line => ReplaceLineBreakpoint(line, request.DestinationPath, line.Line, line.Action,
                        request.SuppressBinding ? true : null),
                    CommandBreakpoint command => ReplaceNativeBreakpoint(command, CopyCommand(command, request.DestinationPath),
                        () => CopyCommand(command, command.Script)),
                    VariableBreakpoint variable => ReplaceNativeBreakpoint(variable, CopyVariable(variable, request.DestinationPath),
                        () => CopyVariable(variable, variable.Script)),
                    _ => false
                };
                if (accepted)
                {
                    moved.Add(point.Id);
                }
            }
            return moved;
        }, context, cancellationToken);

        static CommandBreakpoint CopyCommand(CommandBreakpoint point, string path) => new(path,
            new WildcardPattern(point.Command, WildcardOptions.IgnoreCase), point.Command, point.Action, point.Id);
        static VariableBreakpoint CopyVariable(VariableBreakpoint point, string path) =>
            new(path, point.Variable, point.AccessMode, point.Action, point.Id);
    }

    private BreakpointInfo PublishBreakpoint(Breakpoint breakpoint)
    {
        var snapshot = ToBreakpointInfo(breakpoint);
        lock (_breakpointSync)
        {
            _breakpoints[snapshot.Id] = (snapshot, breakpoint);
        }

        WriteEvent(_activeEventWriter, new BreakpointChangedEvent(snapshot, false, DateTimeOffset.UtcNow));
        return snapshot;
    }

    private void BindTrackedLineBreakpoints(string sourcePath, IReadOnlyList<LineBreakpointTarget> targets)
    {
        foreach (var target in targets)
        {
            BindTrackedLineBreakpoint(sourcePath, target);
        }
    }

    private bool BindTrackedLineBreakpoint(string sourcePath, LineBreakpointTarget target)
    {
        if (_runspace.Debugger.GetBreakpoint(target.Id) is not LineBreakpoint breakpoint ||
            GetWorkspaceBreakpointState(breakpoint) is not { } state)
        {
            return false;
        }

        if (target.Line is not { } line)
        {
            UpdateWorkspaceBreakpointState(state with { IsBindingSuppressed = true });
        }
        else if ((state.IsBindingSuppressed || line != breakpoint.Line || !SameBreakpointPath(sourcePath, breakpoint.Script)) &&
            !ReplaceLineBreakpoint(breakpoint, sourcePath, line, breakpoint.Action, suppressBinding: false))
        {
            throw new InvalidOperationException($"Could not rebind breakpoint {target.Id}.");
        }

        return true;
    }

    public Task UpdateWorkspaceLineBindingsAsync(string sourcePath, IReadOnlyList<LineBreakpointTarget> targets,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentNullException.ThrowIfNull(targets);
        if (targets.Any(target => target.Line is <= 0))
        {
            throw new ArgumentException("A bound source line must be positive.", nameof(targets));
        }

        return RunBreakpointOperationAsync(() =>
        {
            BindTrackedLineBreakpoints(sourcePath, targets);
            return true;
        }, cancellationToken);
    }

    public Task<bool> TryRebindWorkspaceLineBreakpointAsync(int breakpointId, string sourcePath, int line,
        BreakpointEditContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(line);
        return context is BreakpointEditAdmission { StopId: null }
            ? TryEditBreakpointAsync(() => BindTrackedLineBreakpoint(sourcePath, new(breakpointId, line)), context, cancellationToken)
            : Task.FromResult(false);
    }

    private IReadOnlyList<BreakpointInfo> CaptureTrackedLineBindings(IReadOnlyList<LineBreakpointTarget> targets) =>
        targets.Select(target => _runspace.Debugger.GetBreakpoint(target.Id)).OfType<LineBreakpoint>()
            .Where(breakpoint => GetWorkspaceBreakpointState(breakpoint) is not null).Select(ToLineBreakpointInfo).ToArray();

    private void RestoreTrackedLineBindings(IReadOnlyList<BreakpointInfo> previousBindings)
    {
        foreach (var previous in previousBindings)
        {
            if (_runspace.Debugger.GetBreakpoint(previous.Id) is not LineBreakpoint native ||
                GetWorkspaceBreakpointState(native) is not { } state)
            {
                continue;
            }
            var restored = state with { IsBindingSuppressed = previous.IsBindingSuppressed };
            // Replace to queue a fresh sequence-point binding after running the dirty source.
            if (previous.Line != native.Line || !SameBreakpointPath(previous.Path, native.Script) ||
                native.Enabled != restored.IsEffectivelyEnabled(WorkspaceBreakpointsMuted))
            {
                ReplaceLineBreakpoint(native, previous.Path, previous.Line, native.Action, previous.IsBindingSuppressed);
            }
            else if (previous.IsBindingSuppressed != state.IsBindingSuppressed)
            {
                UpdateWorkspaceBreakpointState(restored);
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

        if (GetWorkspaceBreakpointState(breakpoint) is { } state)
        {
            UpdateWorkspaceBreakpointState(state with { DesiredEnabled = enabled });
            return true;
        }

        return (enabled ? debugger.EnableBreakpoint(breakpoint) : debugger.DisableBreakpoint(breakpoint)) is not null;
    }

    private static bool SameBreakpointPath(string left, string right) =>
        string.Equals(left, right, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private LineBreakpointPolicy? GetBreakpointPolicy(LineBreakpoint breakpoint) =>
        breakpoint.Action is { } action && _breakpointPolicies.TryGetValue(action, out var policy) ? policy : null;

    private BreakpointInfo ToLineBreakpointInfo(LineBreakpoint breakpoint)
    {
        var policy = GetBreakpointPolicy(breakpoint);
        var tracepoint = GetTracepointRegistration(breakpoint)?.Info;
        var customAction = breakpoint.Action is not null && policy is null && tracepoint is null;
        var state = GetWorkspaceBreakpointState(breakpoint);
        return new BreakpointInfo(breakpoint.Id, breakpoint.Script ?? string.Empty, breakpoint.Line, breakpoint.Column,
            state?.DesiredEnabled ?? breakpoint.Enabled)
        {
            Condition = policy?.Condition,
            HitFilter = policy?.HitFilter,
            Tracepoint = tracepoint,
            HasCustomAction = customAction,
            IsWorkspaceOwned = state is not null,
            IsBindingSuppressed = state?.IsBindingSuppressed == true,
            IsMuted = state is not null && WorkspaceBreakpointsMuted,
            HitCount = breakpoint.HitCount
        };
    }

    private BreakpointInfo ToBreakpointInfo(Breakpoint breakpoint, bool includeWorkspaceMetadata = true)
    {
        if (breakpoint is LineBreakpoint line)
        {
            return includeWorkspaceMetadata ? ToLineBreakpointInfo(line) :
                new BreakpointInfo(line.Id, line.Script ?? string.Empty, line.Line, line.Column, line.Enabled)
                {
                    HasCustomAction = line.Action is not null,
                    HitCount = line.HitCount
                };
        }

        var state = includeWorkspaceMetadata ? GetWorkspaceBreakpointState(breakpoint) : null;
        var snapshot = new BreakpointInfo(breakpoint.Id, breakpoint.Script ?? string.Empty, 0, 0,
            state?.DesiredEnabled ?? breakpoint.Enabled)
        {
            HasCustomAction = breakpoint.Action is not null,
            IsWorkspaceOwned = state is not null,
            IsMuted = state is not null && WorkspaceBreakpointsMuted,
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

    private ScriptBlock CreateBreakpointPolicyAction(LineBreakpointPolicy policy)
    {
        if (policy.Condition is { } condition)
        {
            var expression = Parser.ParseInput(condition, out _, out var conditionErrors);
            if (conditionErrors.Length > 0)
            {
                throw new InvalidOperationException(conditionErrors[0].Message);
            }
            if (expression is not { ParamBlock: null, BeginBlock: null, ProcessBlock: null, CleanBlock: null,
                    EndBlock: { Unnamed: true, Statements: [PipelineAst { PipelineElements: [CommandExpressionAst { Redirections.Count: 0 }] }] } })
            {
                throw new InvalidOperationException("Enter a single PowerShell expression, such as $item -eq 3.");
            }
        }

        // The SDK passes the native breakpoint as $_ after incrementing HitCount.
        // Check that count first so an unmatched hit never evaluates the user condition.
        var guard = policy.HitFilter is { } filter ? GetHitFilterExpression(filter) : null;
        var conditionSource = policy.Condition;
        var expressionSource = (guard, conditionSource) switch
        {
            ({ } countCheck, { } userCheck) => $"({countCheck}) -and (\n{userCheck}\n)",
            ({ } countCheck, null) => countCheck,
            _ => conditionSource
        };
        var action = Parser.ParseInput($"if (\n{expressionSource}\n) {{ break }}", out _, out var errors);
        if (errors.Length > 0)
        {
            throw new InvalidOperationException(errors[0].Message);
        }

        var scriptBlock = action.GetScriptBlock();
        _breakpointPolicies.Add(scriptBlock, policy);
        return scriptBlock;
    }

    private static string GetHitFilterExpression(BreakpointHitFilter filter)
    {
        var count = filter.Count.ToString(CultureInfo.InvariantCulture);
        return filter.Mode switch
        {
            BreakpointHitMode.Exactly => $"$_.PSBase.HitCount -eq {count}",
            BreakpointHitMode.AtLeast => $"$_.PSBase.HitCount -ge {count}",
            BreakpointHitMode.Multiple => $"($_.PSBase.HitCount % {count}) -eq 0",
            _ => throw new ArgumentOutOfRangeException(nameof(filter))
        };
    }
}
