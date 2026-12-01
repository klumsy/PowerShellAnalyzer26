using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;

namespace PowerShellAnalyzer.Tests;

public sealed partial class OwnedScriptDebuggerUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestartWaitsForTheRunningInvocationAndRechecksTheSource(bool editDuringHandoff)
    {
        using var gate = new DebuggerPauseTestGate();
        var source = $$"""
            $witness = Join-Path $PSScriptRoot 'release.txt'
            $first = -not [IO.File]::Exists($witness)
            [IO.File]::AppendAllText($witness, ([runspace]::DefaultRunspace.InstanceId.ToString() + "`n"))
            if ($first) {
                'retired invocation output'
                {{gate.Call}}
            }
            'completed fresh invocation'
            """;
        using var files = new ScriptFile(source);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var token = TestContext.Current.CancellationToken;
        var owner = Assert.Single(shell.ViewModel.Runspaces);
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var restart = Button(window, "OwnedDebugRestart");
        Assert.False(restart.IsEnabled);
        Click(window, Button(window, "OwnedDebugLaunch"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && restart.IsEnabled);
        var firstFrame = debugger.SelectedFrame;
        Click(window, Button(window, "OwnedDebugContinue"));
        try
        {
            await gate.Entered.WaitAsync(TimeSpan.FromSeconds(8), token);
            await UiTestHost.WaitForAsync(() => restart.IsEnabled && debugger.Output.Contains("retired invocation output"));
            Assert.True(restart.Focus());
            Press(window, Key.F5, PhysicalKey.F5, RawInputModifiers.Control | RawInputModifiers.Shift);
            await UiTestHost.WaitForAsync(() => debugger.Status == "Restarting" && !debugger.CanRestart);
            Assert.Single(await File.ReadAllLinesAsync(files.ReleasePath, token));
            Assert.Contains("retired invocation output", debugger.Output);
            Assert.False(debugger.CanStop || debugger.CanDetach || debugger.CanResume);
            if (editDuringHandoff)
            {
                shell.ViewModel.SelectedDocument!.Text = "'draft changed during restart'\n";
            }
            else
            {
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-restarting-640.png", shell.ContentRoot)));
            }
        }
        finally
        {
            gate.Release();
        }

        if (editDuringHandoff)
        {
            await UiTestHost.WaitForAsync(() => debugger.Status == "Script changed");
            Assert.False(restart.IsEnabled);
            Assert.Null(debugger.StopId);
            Assert.Contains("retired invocation output", debugger.Output);
            Assert.DoesNotContain("completed fresh invocation", debugger.Output);
            Assert.Single(await File.ReadAllLinesAsync(files.ReleasePath, token));
            Assert.Equal(source, await File.ReadAllTextAsync(files.Path, token));
            return;
        }

        await UiTestHost.WaitForAsync(() => debugger.CanResume && !ReferenceEquals(firstFrame, debugger.SelectedFrame));
        Assert.Contains(":1:", debugger.Location);
        Assert.Empty(debugger.Output);
        Assert.Single(await File.ReadAllLinesAsync(files.ReleasePath, token));
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed" && restart.IsEnabled);
        Assert.Contains("completed fresh invocation", debugger.Output);
        Assert.DoesNotContain("retired invocation output", debugger.Output);
        var stoppedFrame = debugger.SelectedFrame;

        Click(window, restart);
        await UiTestHost.WaitForAsync(() => debugger.CanResume && !ReferenceEquals(stoppedFrame, debugger.SelectedFrame));
        Assert.Empty(debugger.Output);
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed");
        var runspaces = await File.ReadAllLinesAsync(files.ReleasePath, token);
        Assert.Equal(3, runspaces.Length);
        Assert.Equal(3, runspaces.Select(Guid.Parse).Distinct().Count());
        Assert.Same(window, Assert.Single(shell.Window.OwnedWindows));
        Assert.Same(owner, Assert.Single(shell.ViewModel.Runspaces));
        Assert.Equal(source, await File.ReadAllTextAsync(files.Path, token));
    }

    [AvaloniaFact]
    public async Task RestartFromAPausedBreakpointRecapturesConditionsAndRequiresFreshApproval()
    {
        using var files = new ScriptFile("$reading = 42\n'before condition'\n'conditional target'\n");
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var owner = Assert.Single(vm.Runspaces);
        await vm.OpenDocumentFromPathAsync(files.Path, token);
        await ToggleLineAsync(vm, 3);
        var point = Assert.Single(owner.Session.GetBreakpointSnapshot());
        Assert.True(await owner.Session.SetLineBreakpointConditionAsync(point.Id, "$true # first approval", token));
        var (window, debugger) = OpenOwned(shell.Window);
        Click(window, window.FindControl<CheckBox>("OwnedDebugReviewConditions")!);
        Click(window, Button(window, "OwnedDebugLaunch"));
        await UiTestHost.WaitForAsync(() => debugger.IsReviewingConditions);
        Assert.Contains("first approval", debugger.ConditionReviewText);
        Click(window, Button(window, "OwnedDebugApproveConditions"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.Location.Contains(":3:") && debugger.Output.Contains("before condition"));
        Assert.DoesNotContain("conditional target", debugger.Output);

        var marker = files.ReleasePath.Replace("'", "''", StringComparison.Ordinal);
        var changedCondition = $"$([IO.File]::WriteAllText('{marker}', 'approved again'); $reading -eq 42)";
        Assert.True(await owner.Session.SetLineBreakpointConditionAsync(point.Id, changedCondition, token));
        Click(window, Button(window, "OwnedDebugRestart"));
        await UiTestHost.WaitForAsync(() => debugger.IsReviewingConditions);
        Assert.Contains(changedCondition, debugger.ConditionReviewText);
        Assert.DoesNotContain("first approval", debugger.ConditionReviewText);
        Assert.Contains("before condition", debugger.Output);
        Assert.Null(debugger.StopId);
        Assert.False(File.Exists(files.ReleasePath));

        Click(window, Button(window, "OwnedDebugApproveConditions"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.Location.Contains(":1:"));
        Assert.Empty(debugger.Output);
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.Location.Contains(":3:"));
        Assert.Equal("approved again", await File.ReadAllTextAsync(files.ReleasePath, token));
        Assert.Equal(0, Assert.Single(owner.Session.GetBreakpointSnapshot()).HitCount);
        Click(window, Button(window, "OwnedDebugStop"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Stopped");
        Assert.DoesNotContain("conditional target", debugger.Output);
    }

    [AvaloniaFact]
    public async Task RestartRefusesADirtySourceWithoutRetiringTheCurrentStop()
    {
        using var files = new ScriptFile("'original'\n");
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        Click(window, Button(window, "OwnedDebugLaunch"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        var frame = debugger.SelectedFrame;
        shell.ViewModel.SelectedDocument!.Text = "'not saved'\n";
        Click(window, Button(window, "OwnedDebugRestart"));
        Assert.Contains("original unchanged saved script", debugger.Notice);
        Assert.True(debugger.CanResume);
        Assert.Same(frame, debugger.SelectedFrame);
        Assert.Empty(debugger.Output);
        Assert.Equal("'original'\n", await File.ReadAllTextAsync(files.Path, token));
        Click(window, Button(window, "OwnedDebugStop"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Stopped");
    }
}
