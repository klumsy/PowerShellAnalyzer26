using System.Management.Automation;
using System.Reflection;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class OwnedVariableDispatchStackTests
{
    [Theory]
    [InlineData("CheckVariableRead")]
    [InlineData("CheckVariableWrite")]
    public void NativeDispatchSurvivesInliningButRequiresTheAdjacentEngineChain(string checkName)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var debugger = typeof(Debugger).Assembly.GetType("System.Management.Automation.ScriptDebugger", throwOnError: true)!;
        var dispatcher = Assert.IsAssignableFrom<MethodInfo>(debugger.GetMethod("GetVariableBreakpointsToTrigger", flags));
        var check = Assert.IsAssignableFrom<MethodInfo>(debugger.GetMethod(checkName, flags));
        var trigger = Assert.IsAssignableFrom<MethodInfo>(typeof(Breakpoint).GetMethod("Trigger", flags, Type.EmptyTypes));
        var variableTrigger = Assert.IsAssignableFrom<MethodInfo>(typeof(VariableBreakpoint).GetMethod("Trigger", flags, [typeof(string), typeof(bool)]));
        var predicate = Assert.Single(debugger.GetNestedTypes(BindingFlags.NonPublic)
            .Select(type => type.GetMethod("<GetVariableBreakpointsToTrigger>b__0", flags)).OfType<MethodInfo>());
        var iterator = typeof(Enumerable).Assembly.GetType("System.Linq.Enumerable+IEnumerableWhereIterator`1", throwOnError: true)!;
        var toList = Assert.IsAssignableFrom<MethodInfo>(iterator.MakeGenericType(typeof(VariableBreakpoint)).GetMethod(nameof(Enumerable.ToList)));
        var unrelated = MethodBase.GetCurrentMethod();

        Assert.True(OwnedDebuggerNativeContext.IsVariableDispatchStack([dispatcher]));
        Assert.True(OwnedDebuggerNativeContext.IsVariableDispatchStack([trigger, variableTrigger, predicate, toList, check]));
        Assert.True(OwnedDebuggerNativeContext.IsVariableDispatchStack([trigger, toList, check]));
        Assert.False(OwnedDebuggerNativeContext.IsVariableDispatchStack([trigger, check]));
        Assert.False(OwnedDebuggerNativeContext.IsVariableDispatchStack([trigger, toList, unrelated, check]));
        Assert.False(OwnedDebuggerNativeContext.IsVariableDispatchStack([trigger, unrelated, toList, check]));
        Assert.False(OwnedDebuggerNativeContext.IsVariableDispatchStack([unrelated, toList, check]));
        Assert.False(OwnedDebuggerNativeContext.IsVariableDispatchStack([trigger, toList]));
    }
}
