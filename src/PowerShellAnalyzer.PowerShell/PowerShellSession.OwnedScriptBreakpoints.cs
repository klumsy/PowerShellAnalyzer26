using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private static IReadOnlyList<(OwnedScriptBreakpoint Spec, int Column)> ResolveOwnedScriptBreakpoints(OwnedDebugInvocation? invocation)
    {
        if (invocation is not { Breakpoints.Count: > 0 })
        {
            return [];
        }

        if (invocation.Breakpoints.Any(point => point.Line < 1 || point.HitFilter is { IsValid: false }) ||
            invocation.Breakpoints.Select(point => point.Line).Distinct().Count() != invocation.Breakpoints.Count)
        {
            throw new DebugSourceVerificationException("Invalid or duplicate owned breakpoint locations or hit rules.");
        }
        var requested = invocation.Breakpoints.ToDictionary(point => point.Line);
        return FindExecutableStatementStarts(invocation.Request.ExpectedSavedFileText!)
            .Where(position => requested.ContainsKey(position.StartLineNumber))
            .Select(position => (Line: position.StartLineNumber, Column: position.StartColumnNumber)).Distinct()
            .GroupBy(position => position.Line).Where(group => group.Count() == 1)
            .Select(group => (requested[group.Key], group.Single().Column)).ToArray();
    }

    private void InstallOwnedScriptBreakpoints(OwnedDebugInvocation invocation,
        IReadOnlyList<(OwnedScriptBreakpoint Spec, int Column)> locations)
    {
        // These IDs belong only to this invocation, never to the workbench or its persistence.
        foreach (var (spec, column) in locations)
        {
            ScriptBlock? action = null;
            string? actionSource = null;
            if (spec.HitFilter is { } filter)
            {
                // If the bridge is unavailable, request a native callback without an admission token.
                // The stop handler fails the owned run instead of treating this as an unconditional hit.
                actionSource = $$"""
                    # Private hit guard {{Guid.NewGuid():N}}
                    try {
                        if ($ExecutionContext.SessionState.LanguageMode -ne 'FullLanguage' -or
                            [PowerShellAnalyzer.PowerShell.PowerShellSession+OwnedBreakpointHitAction]::ShouldBreak($_)) { break }
                    } catch { break }
                    """;
                action = ScriptBlock.Create(actionSource);
                action.DebuggerHidden = true;
                _breakpointPolicies.Add(action, new(null, filter));
            }
            var point = _runspace.Debugger.SetLineBreakpoint(invocation.Request.SourcePath!, spec.Line, column, action);
            var binding = new OwnedScriptBreakpointBinding(invocation, point, spec.HitFilter, actionSource);
            invocation.NativeBreakpoints.Add(binding);
            if (!ReferenceEquals(_runspace.Debugger.GetBreakpoint(point.Id), point))
            {
                throw new DebugSourceVerificationException($"PowerShell could not bind the owned breakpoint at line {spec.Line}.");
            }
            if (action is not null)
            {
                OwnedBreakpointHitAction.Register(binding);
            }
        }
    }

    private void ClearOwnedScriptBreakpoints(OwnedDebugInvocation invocation)
    {
        List<Exception>? failures = null;
        try
        {
            foreach (var binding in invocation.NativeBreakpoints)
            {
                var point = binding.Point;
                try
                {
                    OwnedBreakpointHitAction.Unregister(point);
                    if (ReferenceEquals(_runspace.Debugger.GetBreakpoint(point.Id), point))
                    {
                        _runspace.Debugger.RemoveBreakpoint(point);
                    }
                }
                catch (Exception error)
                {
                    // A synchronous removal observer can throw after the SDK removes the point.
                    (failures ??= []).Add(error);
                }
                finally
                {
                    // Retain the policy through the removal notification, not beyond teardown.
                    if (point.Action is { } action)
                    {
                        _breakpointPolicies.Remove(action);
                    }
                }
            }
        }
        finally
        {
            invocation.NativeBreakpoints.Clear();
        }

        if (failures is [var failure])
        {
            ExceptionDispatchInfo.Throw(failure);
        }
        if (failures is not null)
        {
            throw new AggregateException("Multiple owned breakpoint removals failed.", failures);
        }
    }

    private bool ShouldBreakAtOwnedHit(OwnedScriptBreakpointBinding binding)
    {
        var debugger = _runspace.Debugger;
        if (!ReferenceEquals(Runspace.DefaultRunspace, _runspace) || !debugger.InBreakpoint ||
            !ReferenceEquals(debugger.GetBreakpoint(binding.Point.Id), binding.Point))
        {
            return false;
        }

        lock (_debugSync)
        {
            if (binding.Invocation.Lease is not { } lease || !OwnsRunningInvocation(lease))
            {
                return false;
            }
        }

        // DebuggerHidden does not hide the action frame from this API. Prove it, then inspect
        // exactly the next frame, never a matching caller farther down the stack.
        using var frames = debugger.GetCallStack().GetEnumerator();
        var point = binding.Point;
        var verified = frames.MoveNext() && string.IsNullOrEmpty(frames.Current.ScriptName) &&
            string.Equals(frames.Current.Position?.StartScriptPosition.GetFullScript(), binding.ActionSource, StringComparison.Ordinal) &&
            frames.MoveNext() && frames.Current.Position is { } hit && SameCursorSourcePath(frames.Current.ScriptName, point.Script) &&
            (hit.StartLineNumber, hit.StartColumnNumber) == (point.Line, point.Column) &&
            string.Equals(hit.StartScriptPosition.GetFullScript(), binding.Invocation.Request.ExpectedSavedFileText, StringComparison.Ordinal);

        lock (_debugSync)
        {
            if (binding.Invocation.Lease is not { } lease || !OwnsRunningInvocation(lease))
            {
                return false;
            }
            binding.AdmittedHitCount = null;
            if (!verified)
            {
                // Do not let an unverified dispatch silently consume a hit, even if below N.
                return true;
            }
            var count = point.HitCount;
            var filter = binding.HitFilter!;
            var matches = filter.Mode switch
            {
                BreakpointHitMode.Exactly => count == filter.Count,
                BreakpointHitMode.AtLeast => count >= filter.Count,
                BreakpointHitMode.Multiple => count % filter.Count == 0,
                _ => false
            };
            if (matches)
            {
                binding.AdmittedHitCount = count;
            }
            return matches;
        }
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

    internal sealed class OwnedScriptBreakpointBinding(OwnedDebugInvocation invocation, LineBreakpoint point,
        BreakpointHitFilter? hitFilter, string? actionSource)
    {
        internal OwnedDebugInvocation Invocation { get; } = invocation;
        internal LineBreakpoint Point { get; } = point;
        internal BreakpointHitFilter? HitFilter { get; } = hitFilter;
        internal string? ActionSource { get; } = actionSource;
        internal int? AdmittedHitCount { get; set; } // _debugSync
    }

    // Public only for the native action. The weak registration is keyed by the exact private SDK object.
    public static class OwnedBreakpointHitAction
    {
        private static readonly ConditionalWeakTable<LineBreakpoint, OwnedScriptBreakpointBinding> Bindings = new();

        internal static void Register(OwnedScriptBreakpointBinding binding) => Bindings.Add(binding.Point, binding);

        internal static void Unregister(LineBreakpoint point) => Bindings.Remove(point);

        internal static OwnedScriptBreakpointBinding? GetRegisteredBinding(LineBreakpoint point) =>
            Bindings.TryGetValue(point, out var binding) ? binding : null;

        public static bool ShouldBreak(LineBreakpoint point) => point is not null && GetRegisteredBinding(point) is { } binding &&
            binding.Invocation.Owner.ShouldBreakAtOwnedHit(binding);
    }
}
