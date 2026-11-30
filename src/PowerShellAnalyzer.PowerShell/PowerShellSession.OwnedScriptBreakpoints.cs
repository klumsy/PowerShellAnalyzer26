using System.Management.Automation;
using System.Management.Automation.Language;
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
        // Compile the entire plan without discovery before registering any native breakpoint.
        var plans = locations.Select(location => PrepareOwnedBreakpointAction(location.Spec, location.Column)).ToArray();
        // These IDs belong only to this invocation, never to the workbench or its persistence.
        foreach (var (spec, column, action, actionSource, conditionKey) in plans)
        {
            if (action is not null)
            {
                _breakpointPolicies.Add(action, new(spec.Condition, spec.HitFilter));
            }
            var point = _runspace.Debugger.SetLineBreakpoint(invocation.Request.SourcePath!, spec.Line, column, action);
            var binding = new OwnedScriptBreakpointBinding(invocation, point, spec.HitFilter, actionSource, conditionKey);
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

    private const string OwnedHitBridge = "[PowerShellAnalyzer.PowerShell.PowerShellSession+OwnedBreakpointHitAction]";

    private static (OwnedScriptBreakpoint Spec, int Column, ScriptBlock? Action, string? Source, string? ConditionKey)
        PrepareOwnedBreakpointAction(OwnedScriptBreakpoint spec, int column)
    {
        if (spec.Condition is null && spec.HitFilter is null)
        {
            return (spec, column, null, null, null);
        }

        var key = Guid.NewGuid().ToString("N");
        if (spec.Condition is { } condition &&
            (CommandSignatureContext.ParseWithoutDiscovery(condition, out _, out var errors) is not
                { ParamBlock: null, BeginBlock: null, ProcessBlock: null, CleanBlock: null, UsingStatements.Count: 0,
                    EndBlock: { Unnamed: true, Statements: [PipelineAst { PipelineElements: [CommandExpressionAst { Redirections.Count: 0 }] }] } } expression ||
             errors.Length != 0 || condition.Contains("#requires", StringComparison.OrdinalIgnoreCase) ||
             expression.Find(node => node is BreakStatementAst or ContinueStatementAst or ReturnStatementAst or ExitStatementAst or
                 UsingExpressionAst, searchNestedScriptBlocks: true) is not null))
        {
            throw new DebugSourceVerificationException($"The owned condition at line {spec.Line} needs a single expression without discovery directives or explicit flow control.");
        }

        // An unavailable bridge requests a callback without admission. The callback fails closed.
        var source = spec.Condition is null ? $$"""
            # Private hit guard {{key}}
            try {
                if ($ExecutionContext.SessionState.LanguageMode -ne 'FullLanguage' -or
                    {{OwnedHitBridge}}::ShouldBreak($_)) { break }
            } catch { break }
            """ : $$"""
            # Private condition guard {{key}}
            try {
                if ($ExecutionContext.SessionState.LanguageMode -ne 'FullLanguage') { break }
                try {
                    if ({{OwnedHitBridge}}::TryEnterCondition($_) -and (
                        {{spec.Condition}}
                    )) {
                        if ($ExecutionContext.SessionState.LanguageMode -ne 'FullLanguage' -or
                            {{OwnedHitBridge}}::AcceptCondition('{{key}}')) { break }
                    }
                    if ($ExecutionContext.SessionState.LanguageMode -ne 'FullLanguage' -or
                        {{OwnedHitBridge}}::NeedsConditionFault($_)) { break }
                } finally {
                    if ($ExecutionContext.SessionState.LanguageMode -eq 'FullLanguage' -and
                        {{OwnedHitBridge}}::ReleaseCondition('{{key}}')) {}
                }
            } catch {
                try {
                    if ({{OwnedHitBridge}}::NeedsConditionFaultAfterError('{{key}}')) { break }
                } catch { break }
            }
            """;
        if (CommandSignatureContext.ParseWithoutDiscovery(source, out _, out var actionErrors) is not { } ast || actionErrors.Length != 0)
        {
            throw new DebugSourceVerificationException($"Could not compile the owned breakpoint at line {spec.Line}.");
        }
        var action = ast.GetScriptBlock();
        action.DebuggerHidden = true;
        return (spec, column, action, source, spec.Condition is null ? null : key);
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
            OwnedBreakpointHitAction.UnregisterConditionalSession(_runspace);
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

    private bool TryAdmitOwnedHit(OwnedScriptBreakpointBinding binding, bool evaluateCondition)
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
        var verified = frames.MoveNext() && IsOwnedActionFrame(binding, frames.Current) &&
            frames.MoveNext() && IsOwnedHitFrame(binding, frames.Current);

        lock (_debugSync)
        {
            if (binding.Invocation.Lease is not { } lease || !OwnsRunningInvocation(lease))
            {
                return false;
            }
            binding.AdmittedHitCount = null;
            binding.UnverifiedConditionHitCount = null;
            if (!verified)
            {
                // Do not let an unverified dispatch silently consume a hit, even if below N.
                if (evaluateCondition)
                {
                    binding.UnverifiedConditionHitCount = point.HitCount;
                }
                return !evaluateCondition;
            }
            var count = point.HitCount;
            var matches = binding.HitFilter switch
            {
                null => true,
                { Mode: BreakpointHitMode.Exactly } filter => count == filter.Count,
                { Mode: BreakpointHitMode.AtLeast } filter => count >= filter.Count,
                { Mode: BreakpointHitMode.Multiple } filter => count % filter.Count == 0,
                _ => false
            };
            if (!matches)
            {
                return false;
            }
            if (evaluateCondition)
            {
                if (binding.Invocation.EvaluatingCondition is not null)
                {
                    return false;
                }
                binding.Invocation.EvaluatingCondition = (binding, count);
            }
            else
            {
                binding.AdmittedHitCount = count;
            }
            return true;
        }
    }

    private static bool IsOwnedActionFrame(OwnedScriptBreakpointBinding binding, CallStackFrame frame) =>
        string.IsNullOrEmpty(frame.ScriptName) &&
        string.Equals(frame.Position?.StartScriptPosition.GetFullScript(), binding.ActionSource, StringComparison.Ordinal);

    private static bool IsOwnedHitFrame(OwnedScriptBreakpointBinding binding, CallStackFrame frame) =>
        frame.Position is { } hit && SameCursorSourcePath(frame.ScriptName, binding.Point.Script) &&
        (hit.StartLineNumber, hit.StartColumnNumber) == (binding.Point.Line, binding.Point.Column) &&
        string.Equals(hit.StartScriptPosition.GetFullScript(), binding.Invocation.Request.ExpectedSavedFileText, StringComparison.Ordinal);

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
        BreakpointHitFilter? hitFilter, string? actionSource, string? conditionKey)
    {
        internal OwnedDebugInvocation Invocation { get; } = invocation;
        internal LineBreakpoint Point { get; } = point;
        internal BreakpointHitFilter? HitFilter { get; } = hitFilter;
        internal string? ActionSource { get; } = actionSource;
        internal string? ConditionKey { get; } = conditionKey;
        internal int AcceptLine { get; } = FindBridgePredicateLine(point.Action, conditionKey, nameof(OwnedBreakpointHitAction.AcceptCondition));
        internal int ReleaseLine { get; } = FindBridgePredicateLine(point.Action, conditionKey, nameof(OwnedBreakpointHitAction.ReleaseCondition));
        internal int? AdmittedHitCount { get; set; } // _debugSync
        internal int? UnverifiedConditionHitCount { get; set; } // _debugSync

        private static int FindBridgePredicateLine(ScriptBlock? action, string? key, string method)
        {
            if (key is null || action?.Ast.Find(node => node is InvokeMemberExpressionAst { Static: true,
                    Member: StringConstantExpressionAst member, Arguments: [StringConstantExpressionAst argument] } &&
                member.Value == method && argument.Value == key, searchNestedScriptBlocks: true) is not { } call)
            {
                return 0;
            }
            for (var node = call.Parent; node is not null; node = node.Parent)
            {
                if (node is IfStatementAst test)
                {
                    return test.Clauses[0].Item1.Extent.StartLineNumber;
                }
            }
            return 0;
        }
    }

    // Public only for the native action. The weak registration is keyed by the exact private SDK object.
    public static class OwnedBreakpointHitAction
    {
        private static readonly ConditionalWeakTable<LineBreakpoint, OwnedScriptBreakpointBinding> Bindings = new();
        private static readonly ConditionalWeakTable<Runspace, PowerShellSession> ConditionalSessions = new();

        internal static void Register(OwnedScriptBreakpointBinding binding)
        {
            Bindings.Add(binding.Point, binding);
            if (binding.ConditionKey is not null)
            {
                ConditionalSessions.TryAdd(binding.Invocation.Owner._runspace, binding.Invocation.Owner);
            }
        }

        internal static void Unregister(LineBreakpoint point) => Bindings.Remove(point);
        internal static void UnregisterConditionalSession(Runspace runspace) => ConditionalSessions.Remove(runspace);

        internal static OwnedScriptBreakpointBinding? GetRegisteredBinding(LineBreakpoint point) =>
            Bindings.TryGetValue(point, out var binding) ? binding : null;

        public static bool ShouldBreak(LineBreakpoint point) => point is not null && GetRegisteredBinding(point) is { ConditionKey: null } binding &&
            binding.Invocation.Owner.TryAdmitOwnedHit(binding, evaluateCondition: false);

        public static bool TryEnterCondition(LineBreakpoint point) => point is not null && GetRegisteredBinding(point) is { ConditionKey: not null } binding &&
            binding.Invocation.Owner.TryAdmitOwnedHit(binding, evaluateCondition: true);

        public static bool NeedsConditionFault(object? point)
        {
            if (point is not LineBreakpoint line || GetRegisteredBinding(line) is not { ConditionKey: not null } binding)
            {
                return false;
            }
            var owner = binding.Invocation.Owner;
            lock (owner._debugSync)
            {
                return binding.UnverifiedConditionHitCount == line.HitCount &&
                    binding.Invocation.Lease is { } lease && owner.OwnsRunningInvocation(lease);
            }
        }

        public static bool NeedsConditionFaultAfterError(string key)
        {
            if (Runspace.DefaultRunspace is not { } runspace || !ConditionalSessions.TryGetValue(runspace, out var owner))
            {
                return false;
            }
            lock (owner._debugSync)
            {
                // A normal throwing condition released the reservation in finally. An error in the
                // epilogue left it behind; ask the native stop handler to fail the owned invocation.
                return owner._activeOwnedDebugInvocation?.EvaluatingCondition is { } hit && hit.Binding.ConditionKey == key;
            }
        }

        private static (OwnedScriptBreakpointBinding Binding, int Count)? FindCondition(string key, bool releasing)
        {
            if (Runspace.DefaultRunspace is not { } runspace || !ConditionalSessions.TryGetValue(runspace, out var owner) ||
                !runspace.Debugger.InBreakpoint)
            {
                return null;
            }
            (OwnedScriptBreakpointBinding Binding, int Count)? current;
            lock (owner._debugSync)
            {
                current = owner._activeOwnedDebugInvocation?.EvaluatingCondition;
            }
            if (current is not { } hit || hit.Binding.ConditionKey != key)
            {
                return null;
            }

            // A condition can read its breakpoint and action text. Do not let it impersonate
            // the generated epilogue by calling the bridge from inside the expression.
            using var frames = runspace.Debugger.GetCallStack().GetEnumerator();
            var line = releasing ? hit.Binding.ReleaseLine : hit.Binding.AcceptLine;
            return line > 0 && frames.MoveNext() && frames.Current.Position?.StartLineNumber == line &&
                IsOwnedActionFrame(hit.Binding, frames.Current) && frames.MoveNext() && IsOwnedHitFrame(hit.Binding, frames.Current)
                ? current : null;
        }

        public static bool AcceptCondition(string key)
        {
            if (FindCondition(key, releasing: false) is not { } hit)
            {
                return false;
            }
            var binding = hit.Binding;
            var owner = binding.Invocation.Owner;
            lock (owner._debugSync)
            {
                if (binding.Invocation.Lease is not { } lease || !owner.OwnsRunningInvocation(lease) ||
                    binding.Invocation.EvaluatingCondition != hit || binding.Point.HitCount != hit.Count)
                {
                    return false;
                }
                binding.AdmittedHitCount = hit.Count;
                return true;
            }
        }

        public static bool ReleaseCondition(string key)
        {
            if (FindCondition(key, releasing: true) is { } hit)
            {
                var binding = hit.Binding;
                lock (binding.Invocation.Owner._debugSync)
                {
                    if (binding.Invocation.EvaluatingCondition == hit)
                    {
                        binding.Invocation.EvaluatingCondition = null;
                    }
                }
            }
            return false;
        }
    }
}
