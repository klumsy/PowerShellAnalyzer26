using System.Collections;
using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Management.Automation.Language;
using System.Management.Automation.Runspaces;
using System.Reflection;
using NativePowerShell = System.Management.Automation.PowerShell;
using StackTrace = System.Diagnostics.StackTrace;

namespace PowerShellAnalyzer.PowerShell;

// Private SDK details that the public stop/action APIs do not expose. Missing or
// unexpected shapes must fail verification, never substitute an inferred source or item.
internal static class OwnedDebuggerNativeContext
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const int UnderbarSlot = 0;
    private static readonly Assembly Engine = typeof(InvocationInfo).Assembly;
    private static readonly Type? NativeDebugger = Engine.GetType("System.Management.Automation.ScriptDebugger");
    private static readonly FieldInfo? NativeStepBreakpoints =
        NativeDebugger?.GetField("s_emptyBreakpointList", BindingFlags.Static | BindingFlags.NonPublic);
    private static readonly FieldInfo? NativeCurrentStop = NativeDebugger?.GetField("_currentInvocationInfo", PrivateInstance);
    private static readonly FieldInfo? NativeDebuggerCommand = NativeDebugger?.GetField("_psDebuggerCommand", PrivateInstance);
    private static readonly MethodInfo? NativeVariableDispatch = NativeDebugger?.GetMethod("GetVariableBreakpointsToTrigger", PrivateInstance,
        [typeof(string), typeof(bool)]);
    private static readonly MethodInfo? NativeCheckVariableRead = NativeDebugger?.GetMethod("CheckVariableRead", PrivateInstance, [typeof(string)]);
    private static readonly MethodInfo? NativeCheckVariableWrite = NativeDebugger?.GetMethod("CheckVariableWrite", PrivateInstance, [typeof(string)]);
    private static readonly MethodInfo? NativeBreakpointTrigger = typeof(Breakpoint).GetMethod("Trigger", PrivateInstance, Type.EmptyTypes);
    private static readonly MethodInfo? NativeVariableTrigger = typeof(VariableBreakpoint).GetMethod("Trigger", PrivateInstance, [typeof(string), typeof(bool)]);
    private static readonly MethodInfo? NativeVariablePredicate = NativeDebugger?.GetNestedTypes(BindingFlags.NonPublic)
        .Select(type => type.GetMethod("<GetVariableBreakpointsToTrigger>b__0", PrivateInstance, [typeof(VariableBreakpoint)]))
        .FirstOrDefault(method => method is { ReturnType: var result } && result == typeof(bool));
    private static readonly MethodInfo? WhereToList = typeof(Enumerable).Assembly
        .GetType("System.Linq.Enumerable+IEnumerableWhereIterator`1")?.GetMethod(nameof(Enumerable.ToList), Type.EmptyTypes);
    private static readonly PropertyInfo? BreakpointList =
        typeof(ReadOnlyCollection<Breakpoint>).GetProperty("Items", PrivateInstance);
    private static readonly FieldInfo? NativePosition = typeof(InvocationInfo).GetField("_scriptPosition", PrivateInstance);
    private static readonly PropertyInfo? FrameContext = typeof(CallStackFrame).GetProperty("FunctionContext", PrivateInstance);
    private static readonly FieldInfo? ContextScriptBlock = FrameContext?.PropertyType.GetField("_scriptBlock", PrivateInstance);
    private static readonly FieldInfo? ContextSequencePoints = FrameContext?.PropertyType.GetField("_sequencePoints", PrivateInstance);
    private static readonly FieldInfo? ContextSequenceIndex = FrameContext?.PropertyType.GetField("_currentSequencePointIndex", PrivateInstance);
    private static readonly PropertyInfo? BreakpointSequencePoints = typeof(LineBreakpoint).GetProperty("SequencePoints", PrivateInstance);
    private static readonly PropertyInfo? BreakpointSequenceIndex = typeof(LineBreakpoint).GetProperty("SequencePointIndex", PrivateInstance);
    private static readonly FieldInfo? ContextTuple = FrameContext?.PropertyType.GetField("_localsTuple", PrivateInstance);
    private static readonly FieldInfo? ContextExecution = FrameContext?.PropertyType.GetField("_executionContext", PrivateInstance);
    private static readonly PropertyInfo? EngineState = ContextExecution?.FieldType.GetProperty("EngineSessionState", PrivateInstance);
    private static readonly PropertyInfo? CurrentScope = EngineState?.PropertyType.GetProperty("CurrentScope", PrivateInstance);
    private static readonly PropertyInfo? ScopeParent = CurrentScope?.PropertyType.GetProperty("Parent", PrivateInstance | BindingFlags.Public);
    private static readonly PropertyInfo? ScopeTuple = CurrentScope?.PropertyType.GetProperty("LocalsTuple", PrivateInstance);
    private static readonly PropertyInfo? ScopeDottedTuples = CurrentScope?.PropertyType.GetProperty("DottedScopes", PrivateInstance);
    private static readonly FieldInfo? ScopeVariables = CurrentScope?.PropertyType.GetField("_variables", PrivateInstance);
    private static readonly Type? TupleType = Engine.GetType("System.Management.Automation.MutableTuple");
    private static readonly FieldInfo? TupleValuesSet = TupleType?.GetField("_valuesSet", PrivateInstance);
    private static readonly MethodInfo? TupleGetValue = TupleType?.GetMethod("GetValue", [typeof(int)]);
    private static readonly MethodInfo? TupleGetAccessPath = TupleType?.GetMethod("GetAccessPath", [typeof(Type), typeof(int)]);
    private static readonly MethodInfo? TupleIsValueSet = TupleType?.GetMethod("IsValueSet", PrivateInstance, [typeof(int)]);

    // Unlike DisplayScriptPosition, this is the extent captured by the native sequence point.
    internal static IScriptExtent? GetSequencePoint(InvocationInfo invocation) => NativePosition?.GetValue(invocation) as IScriptExtent;

    internal static bool CanIdentifyLocalCommand => NativeDebuggerCommand?.FieldType == typeof(NativePowerShell);

    internal static bool CanVerifyVariableAction => NativeVariableDispatch?.ReturnType == typeof(List<VariableBreakpoint>);

    // The variable dispatcher invokes its actions under a native try/finally, without
    // setting InBreakpoint. Keep that proof separate from line and command actions.
    internal static bool IsVariableActionDispatch(Debugger debugger) => NativeDebugger == debugger.GetType() && CanVerifyVariableAction &&
        IsVariableDispatchStack(new StackTrace(fNeedFileInfo: false).GetFrames().Select(frame => frame.GetMethod()).ToArray());

    internal static bool IsVariableDispatchStack(IReadOnlyList<MethodBase?> frames)
    {
        for (var index = 0; index < frames.Count; index++)
        {
            if (Matches(frames[index], NativeVariableDispatch)) return true;
            if (!Matches(frames[index], NativeBreakpointTrigger)) continue;

            // The JIT can inline the dispatcher into the read/write check, and the
            // predicate and variable trigger into ToList. Require the adjacent native
            // chain that remains; an unrelated trigger or read farther down is not proof.
            var caller = index + 1;
            if (caller < frames.Count && Matches(frames[caller], NativeVariableTrigger)) caller++;
            if (caller < frames.Count && Matches(frames[caller], NativeVariablePredicate)) caller++;
            if (caller + 1 < frames.Count && WhereToList is not null &&
                frames[caller] is MethodInfo { Name: nameof(Enumerable.ToList), DeclaringType.IsGenericType: true } enumeration &&
                enumeration.HasSameMetadataDefinitionAs(WhereToList) &&
                (Matches(frames[caller + 1], NativeCheckVariableRead) || Matches(frames[caller + 1], NativeCheckVariableWrite)))
            {
                return true;
            }
        }
        return false;

        static bool Matches(MethodBase? frame, MethodInfo? expected) => expected is not null && Equals(frame, expected);
    }

    internal static bool IsExactActionFrame(CallStackFrame frame, ScriptBlock? action) => action is not null &&
        FrameContext?.GetValue(frame) is { } context && ReferenceEquals(ContextScriptBlock?.GetValue(context), action);

    internal static NativePowerShell? GetRunningLocalCommand(Runspace runspace, string exactCommand, bool allowNamedCompletion = false)
    {
        try
        {
            var debugger = runspace.Debugger;
            // ProcessCommand clones the command but keeps its command string. StopProcessCommand can
            // forward to a pushed debugger, so interrupt only this proved local PowerShell instance.
            return NativeDebugger == debugger.GetType() && CanIdentifyLocalCommand &&
                NativeDebuggerCommand?.GetValue(debugger) is NativePowerShell command && command.IsNested &&
                command.InvocationStateInfo.State == PSInvocationState.Running && ReferenceEquals(command.Runspace, runspace) &&
                command.Commands.Commands is [var invocation] && ReferenceEquals(invocation.CommandText, exactCommand) &&
                (invocation.IsScript || allowNamedCompletion && exactCommand == "TabExpansion2")
                    ? command : null;
        }
        catch (Exception error) when (IsTupleLookupFailure(error) || error is InvalidOperationException)
        {
            return null;
        }
    }

    internal static (CallStackFrame Frame, IScriptExtent Position)? GetLineActionHit(LineBreakpoint point,
        IEnumerable<CallStackFrame> callStack)
    {
        try
        {
            using var frames = callStack.GetEnumerator();
            if (point is not { Action: { } script, HitCount: > 0, Enabled: true } || !frames.MoveNext() ||
                FrameContext?.GetValue(frames.Current) is not { } actionContext ||
                !ReferenceEquals(ContextScriptBlock?.GetValue(actionContext), script) ||
                FindInjectedBreakpointSlot(frames.Current, point) is null || !frames.MoveNext())
            {
                return null;
            }

            // The immediately suspended script frame must be at this point, not at a
            // matching caller or a nearby line chosen by the engine's binding heuristics.
            return GetBoundPoint(point, frames.Current);
        }
        catch (Exception error) when (IsTupleLookupFailure(error))
        {
            return null;
        }
    }

    internal static (CallStackFrame Frame, IScriptExtent Position)? GetSteppedLineHit(Debugger debugger,
        DebuggerStopEventArgs stop, LineBreakpoint point)
    {
        try
        {
            // The pinned engine passes this exact backing list only in the sequence-point
            // branch that skips breakpoint dispatch. An arbitrary empty stop isn't proof.
            if (NativeDebugger != debugger.GetType() || stop.Breakpoints.Count != 0 ||
                NativeStepBreakpoints?.GetValue(null) is not List<Breakpoint> nativeStepList ||
                !ReferenceEquals(BreakpointList?.GetValue(stop.Breakpoints), nativeStepList) ||
                !ReferenceEquals(NativeCurrentStop?.GetValue(debugger), stop.InvocationInfo) ||
                debugger.GetDebuggerStopArgs() is not { } nativeStop ||
                !ReferenceEquals(nativeStop.InvocationInfo, stop.InvocationInfo) ||
                !ReferenceEquals(BreakpointList?.GetValue(nativeStop.Breakpoints), nativeStepList) ||
                GetSequencePoint(stop.InvocationInfo) is not { } position ||
                debugger.GetCallStack().FirstOrDefault() is not { } frame ||
                !ReferenceEquals(frame.Position, position) ||
                GetBoundPoint(point, frame, requireTuple: true) is not { } hit || !ReferenceEquals(hit.Position, position))
            {
                return null;
            }
            return hit;
        }
        catch (Exception error) when (IsTupleLookupFailure(error))
        {
            return null;
        }
    }

    internal static IScriptExtent? GetBoundPlainLineHit(Debugger debugger, DebuggerStopEventArgs stop, LineBreakpoint point)
    {
        try
        {
            // Column zero can bind a continuation or comment to a different physical line.
            // Prove the actual native binding, not merely that the stop occurred in the same file.
            if (point is not { Column: 0, Action: null, HitCount: > 0 } || NativeDebugger != debugger.GetType() ||
                !stop.Breakpoints.Any(hit => ReferenceEquals(hit, point)) ||
                !ReferenceEquals(NativeCurrentStop?.GetValue(debugger), stop.InvocationInfo) ||
                GetSequencePoint(stop.InvocationInfo) is not { } position ||
                debugger.GetCallStack().FirstOrDefault() is not { } frame || !ReferenceEquals(frame.Position, position) ||
                GetBoundPoint(point, frame) is not { } hit || !ReferenceEquals(hit.Position, position))
            {
                return null;
            }
            return position;
        }
        catch (Exception error) when (IsTupleLookupFailure(error))
        {
            return null;
        }
    }

    private static (CallStackFrame Frame, IScriptExtent Position)? GetBoundPoint(LineBreakpoint point, CallStackFrame frame,
        bool requireTuple = false) =>
        point.Enabled && FrameContext?.GetValue(frame) is { } context &&
        (!requireTuple || ContextTuple?.GetValue(context) is not null) &&
        BreakpointSequencePoints?.GetValue(point) is IScriptExtent[] sequence &&
        ReferenceEquals(ContextSequencePoints?.GetValue(context), sequence) &&
        BreakpointSequenceIndex?.GetValue(point) is int index && (uint)index < (uint)sequence.Length &&
        ContextSequenceIndex?.GetValue(context) is int current && current == index
            ? (frame, sequence[index]) : null;

    internal static IReadOnlyDictionary<string, PSVariable>? GetCurrentFrameStoredVariables(CallStackFrame frame)
    {
        try
        {
            // In unoptimized scripts, dynamically assigned locals live in the local
            // table rather than the tuple returned by GetFrameVariables().
            if (FrameContext?.GetValue(frame) is { } context && ContextTuple?.GetValue(context) is { } tuple &&
                ContextExecution?.GetValue(context) is { } execution && EngineState?.GetValue(execution) is { } session &&
                CurrentScope?.GetValue(session) is { } scope && ScopeDottedTuples?.GetValue(scope) is IEnumerable dotted &&
                ReferenceEquals(tuple, dotted.Cast<object>().FirstOrDefault() ?? ScopeTuple?.GetValue(scope)))
            {
                return ScopeVariables?.GetValue(scope) as IReadOnlyDictionary<string, PSVariable>;
            }
        }
        catch (Exception error) when (IsTupleLookupFailure(error))
        {
            // No proved dynamic scope; tuple locals are still available.
        }
        return null;
    }

    internal static InjectedBreakpointSlot? FindInjectedBreakpointSlot(CallStackFrame action, Breakpoint point)
    {
        // Breakpoint.Trigger uses a fresh local scope. The engine's own access path finds the
        // physical leaf for Underbar, including when the action's locals span multiple tuples.
        try
        {
            if (FrameContext?.GetValue(action) is not { } context || ContextTuple?.GetValue(context) is not { } root ||
                !ReferenceEquals(TupleGetValue?.Invoke(root, [UnderbarSlot]), point) ||
                TupleIsValueSet?.Invoke(root, [UnderbarSlot]) is not true ||
                TupleGetAccessPath?.Invoke(null, [root.GetType(), UnderbarSlot]) is not IEnumerable<PropertyInfo> path)
            {
                return null;
            }

            var tuple = root;
            foreach (var property in path)
            {
                if (property?.Name != "Item000")
                {
                    return null;
                }
                var value = property.GetValue(tuple);
                if (ReferenceEquals(value, point) &&
                    TupleValuesSet?.GetValue(tuple) is BitArray { Length: > 0 } values && values[UnderbarSlot])
                {
                    return new(root, values);
                }
                if (value is null || TupleType?.IsInstanceOfType(value) != true)
                {
                    return null;
                }
                tuple = value;
            }
        }
        catch (Exception error) when (IsTupleLookupFailure(error))
        {
            // The exact hit can request a native verification failure instead of evaluating.
        }
        return null;
    }

    private static bool IsTupleLookupFailure(Exception error) => error is TargetInvocationException or MemberAccessException or ArgumentException;

    internal static bool TryInFrameScope<T>(CallStackFrame frame, Func<T> action, out T result)
    {
        result = default!;
        object session;
        object original;
        object selected;
        try
        {
            if (FrameContext?.GetValue(frame) is not { } context || ContextTuple?.GetValue(context) is not { } tuple ||
                ContextExecution?.GetValue(context) is not { } execution || EngineState?.GetValue(execution) is not { } state ||
                CurrentScope is not { CanWrite: true } || CurrentScope.GetValue(state) is not { } initial ||
                ScopeParent is null || ScopeTuple is null || ScopeDottedTuples is null)
                return false;

            session = state;
            original = initial;
            object? scope = original;
            for (var depth = 0; scope is not null && depth < 128; depth++, scope = ScopeParent.GetValue(scope))
            {
                // A dotted caller can share a scope with a different running frame. Do not substitute that scope.
                if (ReferenceEquals(ScopeTuple.GetValue(scope), tuple) && ScopeDottedTuples.GetValue(scope) is IEnumerable dotted &&
                    !dotted.Cast<object>().Any())
                    break;
            }
            if (scope is null || !ReferenceEquals(ScopeTuple.GetValue(scope), tuple) ||
                ScopeDottedTuples.GetValue(scope) is not IEnumerable scopes || scopes.Cast<object>().Any())
                return false;
            selected = scope;
        }
        catch (Exception error) when (IsTupleLookupFailure(error))
        {
            return false;
        }

        try
        {
            CurrentScope.SetValue(session, selected);
            result = action();
            return true;
        }
        finally
        {
            CurrentScope.SetValue(session, original);
        }
    }

    internal readonly struct InjectedBreakpointSlot(object root, BitArray values)
    {
        internal bool TryClear()
        {
            values[UnderbarSlot] = false;
            try
            {
                if (TupleIsValueSet?.Invoke(root, [UnderbarSlot]) is false)
                {
                    return true;
                }
            }
            catch (Exception error) when (IsTupleLookupFailure(error))
            {
                // Restore the bit so the generated failure guard can still identify the point.
            }
            values[UnderbarSlot] = true;
            return false;
        }
    }
}
