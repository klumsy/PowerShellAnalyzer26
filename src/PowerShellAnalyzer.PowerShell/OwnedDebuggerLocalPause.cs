using System.Management.Automation;
using System.Reflection;

namespace PowerShellAnalyzer.PowerShell;

// The SDK's public SetDebuggerStepMode also changes monitored runspaces and jobs.
// Use only the pinned ScriptDebugger's local state transition for an owned pause.
internal static class OwnedDebuggerLocalPause
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Assembly Engine = typeof(Debugger).Assembly;
    private static readonly Type? NativeType = Engine.GetName().Version is { Major: 7, Minor: 7 }
        ? Engine.GetType("System.Management.Automation.ScriptDebugger") : null;
    private static readonly FieldInfo? NativeLock = NativeType?.GetField("_syncObject", PrivateInstance);
    private static readonly FieldInfo? NativeContext = NativeType?.GetField("_context", PrivateInstance);
    private static readonly FieldInfo? NativeState = NativeContext?.FieldType.GetField("_debuggingMode", PrivateInstance);
    private static readonly Type? ModeType = NativeType?.GetNestedType("InternalDebugMode", BindingFlags.NonPublic);
    private static readonly object? Enabled = ModeType?.GetField("Enabled")?.GetValue(null);
    private static readonly object? Disabled = ModeType?.GetField("Disabled")?.GetValue(null);
    private static readonly MethodInfo? SetMode = ModeType is null ? null : NativeType?.GetMethod("SetInternalDebugMode", PrivateInstance, [ModeType]);
    private static readonly MethodInfo? RestoreMode = NativeType?.GetMethod("RestoreInternalDebugMode", PrivateInstance, []);
    private static readonly MethodInfo? ResumeExecution = NativeType?.GetMethod("ResumeExecution", PrivateInstance, [typeof(DebuggerResumeAction)]);
    private static readonly FieldInfo? CurrentAction = NativeType?.GetField("_currentDebuggerAction", PrivateInstance);
    private static readonly FieldInfo? StepMode = NativeType?.GetField("_steppingMode", PrivateInstance);
    private static readonly object? StepIn = StepMode?.FieldType.GetField("StepIn")?.GetValue(null);
    private static readonly object? NoStep = StepMode?.FieldType.GetField("None")?.GetValue(null);
    private static readonly FieldInfo? OverOrOutFrame = NativeType?.GetField("_overOrOutFrame", PrivateInstance);

    internal static bool TryArm(Debugger debugger)
    {
        try
        {
            if (!TryGetContext(debugger, out var sync, out var context))
            {
                return false;
            }

            lock (sync)
            {
                if (debugger.InBreakpoint || (debugger.DebugMode & DebugModes.LocalScript) == 0 ||
                    CurrentAction!.GetValue(debugger) is not DebuggerResumeAction.Continue ||
                    !Equals(StepMode!.GetValue(debugger), NoStep) || OverOrOutFrame!.GetValue(debugger) is not null ||
                    NativeState!.GetValue(context) is not int state ||
                    state != Convert.ToInt32(Disabled) && state != Convert.ToInt32(Enabled))
                {
                    return false;
                }

                // Keep the engine's debugger-mode and system-lockdown checks in the transition.
                SetMode!.Invoke(debugger, [Enabled]);
                if (!Equals(NativeState.GetValue(context), Convert.ToInt32(Enabled)))
                {
                    return false;
                }

                // The local sequence point checks this field. Changing CurrentAction would
                // also make newly monitored targets inherit StepInto.
                StepMode.SetValue(debugger, StepIn);
                return true;
            }
        }
        catch (Exception error) when (IsSdkAccessFailure(error))
        {
            Disarm(debugger);
            return false;
        }
    }

    internal static string? Disarm(Debugger debugger, bool ownedStepOut = false)
    {
        try
        {
            if (TryGetContext(debugger, out var sync, out _))
            {
                lock (sync)
                {
                    var action = CurrentAction!.GetValue(debugger);
                    if (!debugger.InBreakpoint &&
                        (action is DebuggerResumeAction.Continue && Equals(StepMode!.GetValue(debugger), StepIn) ||
                            ownedStepOut && action is DebuggerResumeAction.StepOut))
                    {
                        ResumeExecution!.Invoke(debugger, [DebuggerResumeAction.Continue]);
                        RestoreMode!.Invoke(debugger, null);
                    }
                }
            }
            return null;
        }
        catch (Exception error) when (IsSdkAccessFailure(error))
        {
            return error.InnerException?.Message ?? error.Message;
        }
    }

    private static bool TryGetContext(Debugger debugger, out object sync, out object context)
    {
        if (debugger.GetType() == NativeType && NativeState?.FieldType == typeof(int) &&
            Enabled is not null && Disabled is not null && SetMode?.ReturnType == typeof(void) &&
            RestoreMode?.ReturnType == typeof(void) && ResumeExecution?.ReturnType == typeof(void) &&
            CurrentAction?.FieldType == typeof(DebuggerResumeAction) &&
            StepIn is not null && NoStep is not null && OverOrOutFrame is not null &&
            NativeLock?.GetValue(debugger) is { } nativeLock &&
            NativeContext?.GetValue(debugger) is { } nativeContext)
        {
            sync = nativeLock;
            context = nativeContext;
            return true;
        }

        sync = context = null!;
        return false;
    }

    private static bool IsSdkAccessFailure(Exception error) =>
        error is TargetInvocationException or MemberAccessException or ArgumentException;
}
