using System.Collections;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerDataTipTests
{
    internal static readonly string ScriptPath = TestPaths.GetFixturePath("debugger-datatips.ps1");
    internal const int BreakpointLine = 8;

    [Fact]
    public async Task AutomaticWatchDoesNotTouchManagedGettersToStringOrEnumerators()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        await using var session = new PowerShellSession("watch-preview-traps");
        Assert.NotNull(await session.ToggleLineBreakpointAsync(ScriptPath, BreakpointLine, cancellationToken: ct));
        var escapedPath = ScriptPath.Replace("'", "''", StringComparison.Ordinal);
        var events = await session.ExecuteAsync(
            new ExecutionRequest($"& '{escapedPath}'", ExecutionKind.File, ScriptPath, ScriptPath), ct);
        DebuggerStoppedEvent? stopped = null;
        while (stopped is null)
        {
            stopped = await events.ReadAsync(ct) as DebuggerStoppedEvent;
        }

        var frame = stopped.StopInfo.ActiveFrameIndex;
        var trap = Assert.IsType<DebuggerDataTipTrap>(stopped.StopInfo.Locals.Single(local => local.Name == "aTrap").RawValue);
        var objectResult = await session.EvaluatePausedWatchAsync("$aTrap", frame, DebuggerWatchEvaluationMode.Automatic, ct);
        Assert.Equal($"<{typeof(DebuggerDataTipTrap).FullName}>", objectResult.DisplayValue);
        Assert.Same(trap, Assert.Single(objectResult.OutputObjects));

        var getter = await session.EvaluatePausedWatchAsync("$aTrap.ThrowingProperty", frame, DebuggerWatchEvaluationMode.Automatic, ct);
        Assert.True(getter.RequiresExplicitEvaluation);
        Assert.Empty(getter.OutputObjects);
        Assert.Equal(0, trap.Calls);
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Stop, ct);
        var resumed = false;
        await foreach (var item in events.ReadAllAsync(ct))
        {
            resumed |= item is DebuggerResumedEvent;
        }
        Assert.True(resumed);
        Assert.Equal(0, trap.Calls);
    }

    [Fact]
    public async Task StopSnapshotUsesTheSelectedFrameAndOnlyStandaloneVariableAstExtents()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        await using var session = new PowerShellSession("datatip-snapshot");
        Assert.NotNull(await session.ToggleLineBreakpointAsync(ScriptPath, BreakpointLine, cancellationToken: ct));
        var escapedPath = ScriptPath.Replace("'", "''", StringComparison.Ordinal);
        var events = await session.ExecuteAsync(
            new ExecutionRequest($"& '{escapedPath}'", ExecutionKind.File, ScriptPath, ScriptPath), ct);
        SessionEvent next;
        do
        {
            next = await events.ReadAsync(ct);
        } while (next is not DebuggerStoppedEvent);

        var stopped = (DebuggerStoppedEvent)next;
        var inner = stopped.StopInfo.CallStack.Single(frame => frame.Index == stopped.StopInfo.ActiveFrameIndex);
        var outer = stopped.StopInfo.CallStack.First(frame => frame.Index > inner.Index && frame.ScriptPath == ScriptPath);
        var snapshot = Assert.IsType<DebugDataTipSnapshot>(inner.DataTips);
        var outerSnapshot = Assert.IsType<DebugDataTipSnapshot>(outer.DataTips);
        Assert.Equal(await File.ReadAllTextAsync(ScriptPath, ct), snapshot.SourceText);

        var source = snapshot.SourceText;
        int At(string prefix, string expression)
        {
            var index = source.IndexOf(prefix + expression, StringComparison.Ordinal);
            Assert.True(index >= 0, $"Fixture does not contain '{prefix}{expression}'.");
            return index + prefix.Length;
        }

        void AssertTip(string prefix, string expression, string type, string? value)
        {
            var start = At(prefix, expression);
            var tip = Assert.IsType<DebugDataTip>(snapshot.FindAtOffset(start));
            Assert.Equal((start, start + expression.Length, expression, type, value),
                (tip.StartOffset, tip.EndOffset, tip.Expression, tip.TypeName, tip.DisplayValue));
            Assert.Same(tip, snapshot.FindAtOffset(start + expression.Length - 1));
            Assert.Null(snapshot.FindAtOffset(start + expression.Length));
        }

        AssertTip("        ", "$Shared", "System.String", "inner");
        AssertTip("; ", "${number}", "System.Int32", "42");
        AssertTip("; ", "$nil", "null", "<null>");
        AssertTip("; ", "$aTrap", typeof(DebuggerDataTipTrap).FullName!, null);
        AssertTip("; ", "$items", "System.Object[]", "[1, 2] (2 items)");
        AssertTip("\"", "$Shared", "System.String", "inner");

        Assert.All(new[]
        {
            At("'", "$Shared"), At("\"`", "$Shared"), At("# ", "$Shared"),
            At("        ", "$global:Shared"), At("; ", "$local:shared"), At("; ", "$script:shared"),
            At("; ", "$private:shared"), At("; ", "$env:Shared"), At("; ", "$using:shared"), At("; ", "$variable:shared"),
            At("        ", "$aTrap.ThrowingProperty"), At("; ", "$items[$number]"), At("[", "$number]"),
            At(".(", "$Shared"), At("        ", "$missing"), At("Write-Output ", "@items"), At("& { ", "$Shared")
        }, offset => Assert.Null(snapshot.FindAtOffset(offset)));
        Assert.Null(snapshot.FindAtOffset(At("Invoke-DataTipFixture\n", "$shared")));
        Assert.Null(outerSnapshot.FindAtOffset(At("        ", "$Shared")));
        Assert.Equal("outer", outerSnapshot.FindAtOffset(At("Invoke-DataTipFixture\n", "$shared"))?.DisplayValue);

        var trap = Assert.IsType<DebuggerDataTipTrap>(inner.Locals.Single(local => local.Name == "aTrap").RawValue);
        Assert.Equal(0, trap.Calls);
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        var remaining = new List<SessionEvent>();
        await foreach (var item in events.ReadAllAsync(ct))
        {
            remaining.Add(item);
        }

        Assert.DoesNotContain(remaining, static item => item is ErrorReceivedEvent);
        Assert.Equal(0, trap.Calls);
    }
}

public sealed class DebuggerDataTipTrap : IEnumerable
{
    public int Calls { get; private set; }
    public object ThrowingProperty => Throw<object>();
    public override string ToString() => Throw<string>();
    IEnumerator IEnumerable.GetEnumerator() => Throw<IEnumerator>();

    private T Throw<T>()
    {
        Calls++;
        throw new InvalidOperationException("Passive inspection touched the trap.");
    }
}
