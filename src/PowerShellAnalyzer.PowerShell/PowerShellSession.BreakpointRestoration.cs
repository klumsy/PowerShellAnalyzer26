using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public Task<BreakpointInfo> RestoreWorkspaceBreakpointAsync(
        SavedWorkspaceBreakpoint definition, int? boundLine = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!string.Equals(definition.RunspaceName, Name, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The breakpoint belongs to a different runspace.", nameof(definition));
        }

        return RunBreakpointOperationAsync(() => definition.Kind switch
        {
            BreakpointKind.Line => RestoreWorkspaceLineBreakpoint(definition, boundLine),
            BreakpointKind.Command or BreakpointKind.Variable => RestoreWorkspaceNamedBreakpoint(definition, boundLine),
            _ => throw new ArgumentException("Unknown workspace breakpoint kind.", nameof(definition))
        }, cancellationToken);
    }

    private BreakpointInfo RestoreWorkspaceLineBreakpoint(SavedWorkspaceBreakpoint definition, int? boundLine)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.SourcePath);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(definition.Line);
        ArgumentOutOfRangeException.ThrowIfNegative(definition.Column);
        if (boundLine is { } resolvedLine)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(resolvedLine, nameof(boundLine));
        }

        if (definition.Target is not null || definition.Access is not null || definition.HitFilter is { IsValid: false } ||
            ((definition.Condition is not null || definition.HitFilter is not null) && definition.Tracepoint is not null))
        {
            throw new ArgumentException("Invalid target or conflicting actions for a line breakpoint.", nameof(definition));
        }

        var path = Path.GetFullPath(definition.SourcePath);
        var tracepoint = definition.Tracepoint is { } trace ? PrepareTracepoint(trace) : null;
        var action = tracepoint is not null ? CreateTracepointAction()
            : definition.Condition is not null || definition.HitFilter is not null
                ? CreateBreakpointPolicyAction(new(definition.Condition?.Trim(), definition.HitFilter)) : null;

        return RegisterWorkspaceBreakpoint(
            () => _runspace.Debugger.SetLineBreakpoint(path, boundLine ?? definition.Line, definition.Column, action),
            definition.Enabled, suppressBinding: boundLine is null,
            tracepoint is null ? null : breakpoint => RegisterTracepointAction(action!, breakpoint.Id, tracepoint));
    }

    private BreakpointInfo RestoreWorkspaceNamedBreakpoint(SavedWorkspaceBreakpoint definition, int? boundLine)
    {
        if (boundLine is not null || definition.Line != 0 || definition.Column != 0 ||
            definition.Tracepoint is not null || definition.Anchor is not null)
        {
            throw new ArgumentException("Named breakpoints cannot have a line binding or tracepoint.", nameof(definition));
        }

        var path = definition.SourcePath;
        if (path is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            path = Path.GetFullPath(path);
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(definition.Target);
        var policy = PrepareBreakpointPolicy(definition.Condition, definition.HitFilter);
        var action = policy is null ? null : CreateBreakpointPolicyAction(policy);
        if (definition.Kind == BreakpointKind.Variable)
        {
            var name = ValidatePersistedVariable(definition.Target);
            var access = ToNativeVariableAccess(definition.Access ?? VariableBreakpointAccess.Write);
            return RegisterOwnedNamedBreakpoint(definition.Kind, name, access, path, definition.Enabled, action);
        }

        if (definition.Access is not null)
        {
            throw new ArgumentException("A command breakpoint cannot have a variable access mode.", nameof(definition));
        }

        return RegisterOwnedNamedBreakpoint(definition.Kind, ValidateCommandBreakpointTarget(definition.Target),
            VariableAccessMode.Write, path, definition.Enabled, action);
    }

    private static string ValidatePersistedVariable(string? target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        // Persisted targets contain native names rather than PowerShell expressions.
        var escaped = target.Replace("`", "``", StringComparison.Ordinal)
            .Replace("{", "`{", StringComparison.Ordinal).Replace("}", "`}", StringComparison.Ordinal);
        return NormalizeVariableBreakpointTarget("${" + escaped + "}");
    }

    private BreakpointInfo RegisterWorkspaceBreakpoint(
        Func<Breakpoint> create, bool enabled, bool suppressBinding = false, Action<Breakpoint>? configure = null)
    {
        var debugger = _runspace.Debugger;
        Breakpoint breakpoint;
        // Native Set raises an event synchronously before we can configure the returned ID.
        // Publish only the final state, after native registration, metadata, and disabling succeed.
        _registeringWorkspaceBreakpoint = true;
        try
        {
            breakpoint = _pendingWorkspaceBreakpoint = create();
            if (!ReferenceEquals(debugger.GetBreakpoint(breakpoint.Id), breakpoint))
            {
                throw new InvalidOperationException($"Could not register breakpoint {breakpoint.Id}.");
            }

            configure?.Invoke(breakpoint);
            var state = new WorkspaceBreakpointState(breakpoint, enabled, suppressBinding);
            SetNativeBreakpointEnabled(breakpoint, state.IsEffectivelyEnabled(WorkspaceBreakpointsMuted));
            _workspaceBreakpoints.Add(breakpoint.Id, state);
        }
        catch (Exception exception)
        {
            if (_pendingWorkspaceBreakpoint is { } pending)
            {
                _workspaceBreakpoints.Remove(pending.Id);
                if (ReferenceEquals(debugger.GetBreakpoint(pending.Id), pending) && !debugger.RemoveBreakpoint(pending))
                {
                    throw new InvalidOperationException($"Could not roll back breakpoint {pending.Id}.", exception);
                }
            }

            throw;
        }
        finally
        {
            _pendingWorkspaceBreakpoint = null;
            _registeringWorkspaceBreakpoint = false;
        }

        return PublishBreakpoint(breakpoint);
    }
}
