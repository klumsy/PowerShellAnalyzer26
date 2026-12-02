using System.Management.Automation;
using System.Management.Automation.Language;
using System.Reflection;

namespace PowerShellAnalyzer.PowerShell;

// PowerShell 7.7 keys line bindings by file and source text; different selections
// from that text must have their own sequence-point lists. Keep the live Breakpoint
// objects and ask the engine to invalidate its compiled-source binding instead.
internal static class NativeDebugSelectionBinding
{
    private static readonly Assembly Engine = typeof(Debugger).Assembly;
    private static readonly Type? ScriptDebugger = Engine.GetType("System.Management.Automation.ScriptDebugger");
    private static readonly MethodInfo? Register = ScriptDebugger?.GetMethod("RegisterScriptFile",
        BindingFlags.Instance | BindingFlags.NonPublic, [typeof(string), typeof(string)]);
    private static readonly Type? ExtentType = Engine.GetType("System.Management.Automation.Language.InternalScriptExtent");
    private static readonly PropertyInfo? PositionHelper = ExtentType?.GetProperty("PositionHelper", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly ConstructorInfo? CreateExtent = PositionHelper is null ? null : ExtentType?.GetConstructor(
        BindingFlags.Instance | BindingFlags.NonPublic, [PositionHelper.PropertyType, typeof(int), typeof(int)]);

    internal static IScriptExtent? CreateRange(IScriptExtent first, IScriptExtent last) =>
        Register is not null && CreateExtent is not null && first.GetType() == ExtentType && last.GetType() == ExtentType &&
        PositionHelper?.GetValue(first) is { } position && ReferenceEquals(position, PositionHelper.GetValue(last))
            ? (IScriptExtent?)CreateExtent.Invoke([position, first.StartOffset, last.EndOffset]) : null;

    internal static void RequeueBreakpoints(Debugger debugger, string path)
    {
        if (Register is null || debugger.GetType() != ScriptDebugger)
            throw new InvalidOperationException("This debugger does not support selection source bindings.");

        // Empty text cannot be the captured script of a valid selection. The engine
        // binds pending breakpoints again when it enters the real source frame.
        Register.Invoke(debugger, [path, string.Empty]);
    }
}
