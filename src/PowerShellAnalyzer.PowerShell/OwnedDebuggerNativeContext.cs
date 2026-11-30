using System.Collections;
using System.Management.Automation;
using System.Management.Automation.Language;
using System.Reflection;

namespace PowerShellAnalyzer.PowerShell;

// Two private SDK details that the public stop/action APIs do not expose. Missing or
// unexpected shapes must fail verification, never substitute an inferred source or item.
internal static class OwnedDebuggerNativeContext
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Assembly Engine = typeof(InvocationInfo).Assembly;
    private static readonly FieldInfo? NativePosition = typeof(InvocationInfo).GetField("_scriptPosition", PrivateInstance);
    private static readonly PropertyInfo? FrameContext = typeof(CallStackFrame).GetProperty("FunctionContext", PrivateInstance);
    private static readonly FieldInfo? ContextTuple = FrameContext?.PropertyType.GetField("_localsTuple", PrivateInstance);
    private static readonly Type? TupleType = Engine.GetType("System.Management.Automation.MutableTuple");
    private static readonly FieldInfo? TupleValuesSet = TupleType?.GetField("_valuesSet", PrivateInstance);
    private static readonly MethodInfo? TupleGetValue = TupleType?.GetMethod("GetValue", [typeof(int)]);

    // Unlike DisplayScriptPosition, this is the extent captured by the native sequence point.
    internal static IScriptExtent? GetSequencePoint(InvocationInfo invocation) => NativePosition?.GetValue(invocation) as IScriptExtent;

    internal static BitArray? FindInjectedBreakpointSlot(CallStackFrame action, LineBreakpoint point)
    {
        // Breakpoint.Trigger uses a fresh local scope. Inspect only the already-verified action's
        // own tuple. Non-flat tuples do not share this bit layout, so reject them explicitly.
        try
        {
            if (FrameContext?.GetValue(action) is { } context && ContextTuple?.GetValue(context) is { } tuple &&
                TupleValuesSet?.GetValue(tuple) is BitArray { Length: > 0 and < 128 } values && values[0] &&
                ReferenceEquals(TupleGetValue?.Invoke(tuple, [0]), point))
            {
                return values;
            }
        }
        catch (Exception error) when (error is TargetInvocationException or MemberAccessException or ArgumentException)
        {
            // The exact hit can request a native verification failure instead of evaluating.
        }
        return null;
    }
}
