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
    private const int UnderbarSlot = 0;
    private static readonly Assembly Engine = typeof(InvocationInfo).Assembly;
    private static readonly FieldInfo? NativePosition = typeof(InvocationInfo).GetField("_scriptPosition", PrivateInstance);
    private static readonly PropertyInfo? FrameContext = typeof(CallStackFrame).GetProperty("FunctionContext", PrivateInstance);
    private static readonly FieldInfo? ContextTuple = FrameContext?.PropertyType.GetField("_localsTuple", PrivateInstance);
    private static readonly Type? TupleType = Engine.GetType("System.Management.Automation.MutableTuple");
    private static readonly FieldInfo? TupleValuesSet = TupleType?.GetField("_valuesSet", PrivateInstance);
    private static readonly MethodInfo? TupleGetValue = TupleType?.GetMethod("GetValue", [typeof(int)]);
    private static readonly MethodInfo? TupleGetAccessPath = TupleType?.GetMethod("GetAccessPath", [typeof(Type), typeof(int)]);
    private static readonly MethodInfo? TupleIsValueSet = TupleType?.GetMethod("IsValueSet", PrivateInstance, [typeof(int)]);

    // Unlike DisplayScriptPosition, this is the extent captured by the native sequence point.
    internal static IScriptExtent? GetSequencePoint(InvocationInfo invocation) => NativePosition?.GetValue(invocation) as IScriptExtent;

    internal static InjectedBreakpointSlot? FindInjectedBreakpointSlot(CallStackFrame action, LineBreakpoint point)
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
