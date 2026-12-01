using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultVariableIntegrationTests
{
    [Fact]
    public async Task StoresNativeValuesWithoutClobberingOrAdvancingTheDebugger()
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("result-variable");
        var admission = Assert.IsAssignableFrom<ResultVariableContext>(session.CaptureResultVariableContext());
        var raw = new List<int> { 2, 5, 11 };
        var value = new PSObject(raw);
        value.Properties.Add(new PSNoteProperty("Label", "Relay"));
        var variables = session.NativeRunspace.SessionStateProxy.PSVariable;
        variables.Set("alreadyHere", null);

        Assert.Equal(ResultVariableAssignment.Stored, await session.TryStoreResultVariableAsync(admission, "$packet", value, token));
        var stored = PSObject.AsPSObject(variables.GetValue("packet"));
        Assert.Same(raw, stored.BaseObject);
        Assert.Equal("Relay", stored.Properties["Label"].Value);
        Assert.Equal(ResultVariableAssignment.ExistingVariable,
            await session.TryStoreResultVariableAsync(admission, "PACKET", "different", token));
        Assert.Equal(ResultVariableAssignment.ExistingVariable,
            await session.TryStoreResultVariableAsync(admission, "alreadyHere", "different", token));
        Assert.Null(variables.GetValue("alreadyHere"));
        Assert.Equal(ResultVariableAssignment.InvalidName,
            await session.TryStoreResultVariableAsync(admission, "$global:packet", value, token));
        Assert.Equal(ResultVariableAssignment.InvalidName,
            await session.TryStoreResultVariableAsync(admission, "$bad; Write-Output new", value, token));
        Assert.False(session.NativeRunspace.Debugger.InBreakpoint);
    }

    [Fact]
    public async Task RejectsAResultAssignmentAfterAnExecutionOrAcrossRunspaces()
    {
        var token = TestContext.Current.CancellationToken;
        await using var owner = new PowerShellSession("result-owner");
        await using var other = new PowerShellSession("other-result");
        var admission = Assert.IsAssignableFrom<ResultVariableContext>(owner.CaptureResultVariableContext());
        var output = await owner.ExecuteAsync(new ExecutionRequest("'newer run'"), token);
        await foreach (var _ in output.ReadAllAsync(token))
        {
        }
        Assert.Equal(ResultVariableAssignment.Unavailable, await owner.TryStoreResultVariableAsync(admission, "result", 1, token));
        Assert.Equal(ResultVariableAssignment.Unavailable, await other.TryStoreResultVariableAsync(admission, "result", 1, token));
        Assert.Null(owner.NativeRunspace.SessionStateProxy.PSVariable.Get("result"));
        Assert.Null(other.NativeRunspace.SessionStateProxy.PSVariable.Get("result"));
    }
}
