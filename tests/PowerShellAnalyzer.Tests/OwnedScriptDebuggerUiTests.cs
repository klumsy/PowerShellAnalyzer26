using System.Threading.Channels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed partial class OwnedScriptDebuggerUiTests
{
    [AvaloniaFact]
    public async Task CopiesOnlyScopedNamedBreakpointsAndReviewsTheirNativeHitRules()
    {
        using var files = new ScriptFile("$reading = 12\nWrite-Output 'first packet'\n$reading = 42\n$reading\n");
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var owner = Assert.Single(vm.Runspaces);
        await vm.OpenDocumentFromPathAsync(files.Path, token);
        var command = await owner.Session.AddNamedBreakpointAsync(BreakpointKind.Command, "Write-Output", sourcePath: files.Path,
            cancellationToken: token);
        var variable = await owner.Session.AddNamedBreakpointAsync(BreakpointKind.Variable, "reading", sourcePath: files.Path,
            cancellationToken: token);
        await owner.Session.AddNamedBreakpointAsync(BreakpointKind.Command, "Write-Output", cancellationToken: token);
        var disabled = await owner.Session.AddNamedBreakpointAsync(BreakpointKind.Variable, "reading", VariableBreakpointAccess.Read,
            files.Path, token);
        Assert.True(await owner.Session.SetBreakpointEnabledAsync(disabled.Id, false, token));
        var edit = Assert.IsAssignableFrom<BreakpointEditContext>(owner.Session.CaptureBreakpointEditContext(null));
        const string condition = "$reading -eq 42";
        Assert.True(await owner.Session.TrySetNamedBreakpointPolicyAsync(variable, condition, new(BreakpointHitMode.Exactly, 2), edit, token));
        var expected = owner.Session.GetBreakpointSnapshot();

        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        Click(window, window.FindControl<CheckBox>("OwnedDebugReviewConditions")!);
        Click(window, Button(window, "OwnedDebugLaunch"));
        var preview = window.FindControl<TextBox>("OwnedDebugConditionPreview")!;
        await UiTestHost.WaitForAsync(() => debugger.IsReviewingConditions && preview.IsFocused);
        Assert.Equal($"Variable reading (Write) (exactly 2)\n{condition}", preview.Text);
        Assert.Null(debugger.StopId);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-named-breakpoint-review.png", shell.ContentRoot)));
        Click(window, Button(window, "OwnedDebugApproveConditions"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume);

        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.CanReplace || debugger.CanResume && debugger.Location.Contains(":2:"));
        Assert.True(debugger.CanResume, debugger.Notice);
        var first = Assert.Single(debugger.CaptureStopHistory()[0].BreakpointHits);
        Assert.Equal(("Command", "Write-Output", 1), (first.Kind, first.Target, first.HitCount));
        Assert.NotEqual(command.Id, first.Id);

        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.CanReplace || debugger.CanResume && debugger.Location.Contains(":3:"));
        Assert.True(debugger.CanResume, debugger.Notice);
        var second = Assert.Single(debugger.CaptureStopHistory()[0].BreakpointHits);
        Assert.NotEqual(variable.Id, second.Id);
        Assert.Equal(("Variable", "reading", 2, "Write", "Exactly 2", condition),
            (second.Kind, second.Target, second.HitCount, second.Access, second.HitRule, second.Condition));
        Assert.Contains(debugger.Locals, row => row.Name == "reading" && row.Value == "42");
        Click(window, Button(window, "OwnedDebugBreakpointHits"));
        var history = Assert.Single(window.OwnedWindows.OfType<DebuggerStopHistoryWindow>());
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(history, "owned-named-breakpoint-hits.png", shell.ContentRoot)));
        history.Close();

        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed");
        Assert.Contains("42", debugger.Output);
        Assert.False(owner.IsDebuggerStopped);
        Assert.Equal(expected, owner.Session.GetBreakpointSnapshot());
    }

    [AvaloniaFact]
    public async Task KeyboardReviewFocusesTheExpressionAndEscapeCancelsWithoutRunning()
    {
        using var files = new ScriptFile("'target'\n");
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var owner = Assert.Single(vm.Runspaces);
        await vm.OpenDocumentFromPathAsync(files.Path, token);
        await ToggleLineAsync(vm, 1);
        var point = Assert.Single(owner.Session.GetBreakpointSnapshot());
        Assert.True(await owner.Session.SetLineBreakpointConditionAsync(point.Id, "$true", token));
        var (window, debugger) = OpenOwned(shell.Window);
        var optIn = window.FindControl<CheckBox>("OwnedDebugReviewConditions")!;
        var launch = Button(window, "OwnedDebugLaunch");
        var preview = window.FindControl<TextBox>("OwnedDebugConditionPreview")!;
        await UiTestHost.WaitForAsync(() => optIn.Bounds.Width > 0);
        Assert.True(optIn.Focus());
        Press(Key.Space, PhysicalKey.Space);
        Assert.True(optIn.IsChecked);
        Assert.True(launch.Focus());
        Press(Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => debugger.IsReviewingConditions && preview.IsFocused);
        Assert.Contains("$true", preview.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-condition-keyboard-review.png", shell.ContentRoot)));
        Press(Key.F5, PhysicalKey.F5);
        Press(Key.F10, PhysicalKey.F10);
        Press(Key.F11, PhysicalKey.F11);
        Press(Key.Enter, PhysicalKey.Enter);
        Assert.True(debugger.IsReviewingConditions);
        Assert.True(preview.IsFocused);
        Assert.Null(debugger.StopId);

        Press(Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => debugger.CanLaunch && optIn.IsFocused);
        Assert.False(optIn.IsChecked);
        Press(Key.Space, PhysicalKey.Space);
        Assert.True(launch.Focus());
        Press(Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => debugger.IsReviewingConditions && preview.IsFocused);
        Assert.True(Button(window, "OwnedDebugCancelConditions").Focus());
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => debugger.CanLaunch && optIn.IsFocused);
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.True(debugger.CanLaunch);
        Assert.Empty(debugger.Output);
        Assert.Null(debugger.StopId);
        Assert.Equal(0, Assert.Single(owner.Session.GetBreakpointSnapshot()).HitCount);

        void Press(Key key, PhysicalKey physical)
        {
            window.KeyPress(key, RawInputModifiers.None, physical, null);
            window.KeyRelease(key, RawInputModifiers.None, physical, null);
        }
    }

    [AvaloniaFact]
    public async Task PendingReviewFocusReturnsWhenTheOwnedWindowIsShownAgain()
    {
        using var files = new ScriptFile("'target'\n");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var launcher = new ControlledLauncher();
        var capture = new TaskCompletionSource<OwnedScriptDebuggerViewModel.BreakpointCapture?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        await using var debugger = new OwnedScriptDebuggerViewModel(launcher, files.Path, "'target'\n", () => true,
            (_, _, cancellationToken) => capture.Task.WaitAsync(cancellationToken),
            new PowerShellAnalyzer.Application.Services.CommandTextEditService())
        {
            ReviewBreakpointConditions = true
        };
        var window = new OwnedScriptDebuggerWindow { DataContext = debugger };
        try
        {
            window.Show(shell.Window);
            var launch = Button(window, "OwnedDebugLaunch");
            await UiTestHost.WaitForAsync(() => launch.Bounds.Width > 0);
            Click(window, launch);
            window.Hide();
            capture.SetResult(new([new OwnedScriptBreakpoint(1, Condition: "$true")], _ => Task.FromResult(true)));
            await UiTestHost.WaitForAsync(() => debugger.IsReviewingConditions && !window.IsVisible);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

            window.Show(shell.Window);
            window.Activate();
            var preview = window.FindControl<TextBox>("OwnedDebugConditionPreview")!;
            await UiTestHost.WaitForAsync(() => preview.IsFocused && debugger.IsReviewingConditions);
            Assert.Contains("$true", preview.Text);
            Assert.False(launcher.Launched.Task.IsCompleted);
        }
        finally
        {
            window.ClosePermanently();
        }
    }

    [AvaloniaFact]
    public async Task ConditionsRunOnlyAfterSeparateReviewAndExplicitApproval()
    {
        using var files = new ScriptFile("$reading = 42\n'conditional target'\n");
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var owner = Assert.Single(vm.Runspaces);
        await vm.OpenDocumentFromPathAsync(files.Path, token);
        await ToggleLineAsync(vm, 2);
        var point = Assert.Single(owner.Session.GetBreakpointSnapshot());
        var marker = files.ReleasePath.Replace("'", "''", StringComparison.Ordinal);
        var condition = $"$([IO.File]::WriteAllText('{marker}', 'approved'); $reading -eq 42)";
        Assert.True(await owner.Session.SetLineBreakpointPolicyAsync(point.Id, condition, new(BreakpointHitMode.Exactly, 1), token));

        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var optIn = window.FindControl<CheckBox>("OwnedDebugReviewConditions")!;
        Assert.True(optIn.IsVisible);
        Assert.False(optIn.IsChecked == true);
        Click(window, optIn);
        Click(window, Button(window, "OwnedDebugLaunch"));
        await UiTestHost.WaitForAsync(() => debugger.IsReviewingConditions);
        var preview = window.FindControl<TextBox>("OwnedDebugConditionPreview")!;
        Assert.Equal($"Line 2 (exactly 1)\n{condition}", preview.Text);
        Assert.True(preview.IsReadOnly && preview.IsEffectivelyVisible);
        Assert.Null(debugger.StopId);
        Assert.False(File.Exists(files.ReleasePath));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-breakpoint-condition-review.png", shell.ContentRoot)));

        Click(window, Button(window, "OwnedDebugApproveConditions"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        var entry = debugger.StopId;
        Assert.False(File.Exists(files.ReleasePath));
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != entry);
        Assert.StartsWith($"{Path.GetFileName(files.Path)}:2:", debugger.Location);
        Assert.Equal("approved", await File.ReadAllTextAsync(files.ReleasePath, token));
        Assert.DoesNotContain("conditional target", debugger.Output);
        Assert.False(owner.IsDebuggerStopped);
        Assert.Equal(0, Assert.Single(owner.Session.GetBreakpointSnapshot()).HitCount);
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed");
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReviewCannotAuthorizeAChangedPolicyOrSwitchedOwner(bool switchOwner)
    {
        using var files = new ScriptFile("'entry'\n'conditional target'\n");
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var owner = Assert.Single(vm.Runspaces);
        await vm.OpenDocumentFromPathAsync(files.Path, token);
        await ToggleLineAsync(vm, 2);
        var point = Assert.Single(owner.Session.GetBreakpointSnapshot());
        Assert.True(await owner.Session.SetLineBreakpointConditionAsync(point.Id, "$true # before review", token));

        var (window, debugger) = OpenOwned(shell.Window);
        Click(window, window.FindControl<CheckBox>("OwnedDebugReviewConditions")!);
        Click(window, Button(window, "OwnedDebugLaunch"));
        await UiTestHost.WaitForAsync(() => debugger.IsReviewingConditions);
        Assert.Contains("before review", debugger.ConditionReviewText);
        if (switchOwner)
        {
            await vm.NewRunspaceCommand.ExecuteAsync(null);
            Assert.NotSame(owner, vm.SelectedRunspace);
        }
        else
        {
            Assert.True(await owner.Session.SetLineBreakpointConditionAsync(point.Id, "$false # changed during review", token));
        }

        Click(window, Button(window, "OwnedDebugApproveConditions"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Review expired" && debugger.CanLaunch);
        Assert.Null(debugger.StopId);
        Assert.Empty(debugger.Output);
        Assert.Empty(debugger.ConditionReviewText);
        Assert.False(debugger.ReviewBreakpointConditions);

        vm.SelectedRunspace = owner;
        Click(window, window.FindControl<CheckBox>("OwnedDebugReviewConditions")!);
        Click(window, Button(window, "OwnedDebugLaunch"));
        await UiTestHost.WaitForAsync(() => debugger.IsReviewingConditions);
        Assert.Contains(switchOwner ? "before review" : "changed during review", debugger.ConditionReviewText);
        Click(window, Button(window, "OwnedDebugCancelConditions"));
        await UiTestHost.WaitForAsync(() => debugger.CanLaunch);
        Assert.False(debugger.ReviewBreakpointConditions);
        Assert.Empty(debugger.Output);
    }

    [AvaloniaFact]
    public async Task ContinueHitsVerifiedPlainAndHitRuleBreakpointsButNeverCopiesConditionsOrTrace()
    {
        using var files = new ScriptFile("'entry'\n'disabled'\n'condition'\n'combined'\n'logpoint'\n'plain'\n" +
            "foreach ($item in 1..3) {\n    \"reading $item\"\n}\n 'tail'\n");
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        await vm.OpenDocumentFromPathAsync(files.Path, token);
        foreach (var line in Enumerable.Range(2, 5))
        {
            await ToggleLineAsync(vm, line);
        }
        await ToggleLineAsync(vm, 8);
        var sourcePoints = runspace.Session.GetBreakpointSnapshot().ToDictionary(point => point.Line);
        Assert.True(await runspace.Session.SetLineBreakpointConditionAsync(sourcePoints[3].Id, "$true", token));
        var quotedMarker = files.ReleasePath.Replace("'", "''", StringComparison.Ordinal);
        Assert.True(await runspace.Session.SetLineBreakpointPolicyAsync(sourcePoints[4].Id,
            $"$([IO.File]::WriteAllText('{quotedMarker}', 'unexpected condition'); $false)",
            new BreakpointHitFilter(BreakpointHitMode.Exactly, 1), token));
        Assert.True(await runspace.Session.SetLineBreakpointTracepointAsync(sourcePoints[5].Id, new("should not copy", []), token));
        Assert.True(await runspace.Session.SetLineBreakpointPolicyAsync(sourcePoints[8].Id, null,
            new BreakpointHitFilter(BreakpointHitMode.Multiple, 2), token));
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        Assert.True(await runspace.Session.SetBreakpointEnabledAsync(sourcePoints[2].Id, false, token));

        Click(window, Button(window, "OwnedDebugLaunch"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        var entry = debugger.StopId;
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != entry);
        Assert.StartsWith($"{Path.GetFileName(files.Path)}:6:", debugger.Location);
        Assert.Contains("Verified workspace breakpoint", debugger.Notice);
        Assert.DoesNotContain("tail", debugger.Output);
        Assert.All(runspace.Session.GetBreakpointSnapshot(), point => Assert.Equal(0, point.HitCount));
        Assert.False(runspace.IsDebuggerStopped);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-owned-workspace-breakpoint.png", shell.ContentRoot)));
        var plain = debugger.StopId;
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != plain);
        Assert.StartsWith($"{Path.GetFileName(files.Path)}:8:", debugger.Location);
        Assert.Contains("hit 2, rule: every 2 hits", debugger.Notice);
        await UiTestHost.WaitForAsync(() => window.GetVisualDescendants().OfType<TextBlock>()
            .Any(text => text.Text?.Contains("hit 2, rule: every 2 hits", StringComparison.Ordinal) == true));
        Assert.Contains("reading 1", debugger.Output);
        Assert.DoesNotContain("reading 2", debugger.Output);
        Assert.All(runspace.Session.GetBreakpointSnapshot(), point => Assert.Equal(0, point.HitCount));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-owned-breakpoint-hit-rule.png", shell.ContentRoot)));
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed" && debugger.Output.Contains("tail"));
        Assert.False(File.Exists(files.ReleasePath));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SameLineReplacementNeedsFreshF9OrExplicitRebind(bool rebind)
    {
        const string original = "'entry'\n'old reading'\n'end of run'\n";
        using var files = new ScriptFile(original);
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        await vm.OpenDocumentFromPathAsync(files.Path, token);
        await ToggleLineAsync(vm, 2);
        var oldPoint = Assert.Single(runspace.Breakpoints);
        if (!rebind)
        {
            await vm.CloseDocumentCommand.ExecuteAsync(vm.SelectedDocument);
        }
        await File.WriteAllTextAsync(files.Path, original.Replace("old reading", "new reading", StringComparison.Ordinal), token);
        if (rebind)
        {
            await vm.RevertSelectedDocumentCommand.ExecuteAsync(null);
            Assert.True(oldPoint.CanRebindSource);
        }
        else
        {
            await vm.OpenDocumentFromPathAsync(files.Path, token);
            Assert.False(oldPoint.IsPending);
            Assert.Equal(2, oldPoint.Line);
        }
        Assert.Same(oldPoint, Assert.Single(runspace.Breakpoints));

        var (window, debugger) = OpenOwned(shell.Window);
        Click(window, Button(window, "OwnedDebugLaunch"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed" && debugger.CanReplace);
        Assert.Contains("new reading", debugger.Output);

        if (rebind)
        {
            vm.SelectedDocument!.CaretLine = 2;
            await vm.RebindSourceBreakpointAtCaretAsync(runspace, oldPoint);
            Assert.False(oldPoint.IsUnbound);
        }
        else
        {
            await ToggleLineAsync(vm, 2);
            Assert.Empty(runspace.Breakpoints);
            await ToggleLineAsync(vm, 2);
        }
        (window, debugger) = OpenOwned(shell.Window);
        Click(window, Button(window, "OwnedDebugLaunch"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        var entry = debugger.StopId;
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != entry);
        Assert.Contains(":2:", debugger.Location);
        Assert.Contains("Verified workspace breakpoint", debugger.Notice);
        Assert.DoesNotContain("new reading", debugger.Output);
    }

    [AvaloniaFact]
    public async Task StartRejectsSwitchedOwnerAndUsesCurrentMuteState()
    {
        using var files = new ScriptFile("'entry'\n'eligible if unmuted'\n'tail'\n");
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var owner = Assert.Single(vm.Runspaces);
        await vm.OpenDocumentFromPathAsync(files.Path, token);
        await ToggleLineAsync(vm, 2);
        var (window, debugger) = OpenOwned(shell.Window);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        Assert.NotSame(owner, vm.SelectedRunspace);
        await ToggleLineAsync(vm, 2);
        Click(window, Button(window, "OwnedDebugLaunch"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Workspace changed" && debugger.CanReplace);
        Assert.Empty(debugger.Output);

        vm.SelectedRunspace = owner;
        (window, debugger) = OpenOwned(shell.Window);
        Assert.True(await owner.Session.TrySetWorkspaceBreakpointsMutedAsync(true, token));
        Click(window, Button(window, "OwnedDebugLaunch"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        Assert.True(await owner.Session.TrySetWorkspaceBreakpointsMutedAsync(false, token));
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed");
        Assert.Contains("eligible if unmuted", debugger.Output);
    }

    [AvaloniaFact]
    public async Task BusyWorkbenchCanStartPrivateDebuggingOnlyAfterExplicitlySkippingBreakpointCopy()
    {
        using var files = new ScriptFile("'entry'\n'workspace breakpoint'\n'tail'\n");
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var owner = Assert.Single(shell.ViewModel.Runspaces);
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        await ToggleLineAsync(shell.ViewModel, 2);
        var (window, debugger) = OpenOwned(shell.Window);
        var checkbox = window.FindControl<CheckBox>("OwnedDebugCopyBreakpoints")!;
        Assert.True(checkbox.IsChecked);

        owner.CommandText = $"while (-not (Test-Path -LiteralPath '{files.ReleasePath.Replace("'", "''", StringComparison.Ordinal)}')) {{ Start-Sleep -Milliseconds 20 }}";
        var running = shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        try
        {
            await UiTestHost.WaitForAsync(() => owner.IsBusy);
            Click(window, Button(window, "OwnedDebugLaunch"));
            await UiTestHost.WaitForAsync(() => debugger.Status == "Workspace changed" && checkbox.IsEffectivelyVisible);
            Assert.Null(debugger.StopId);
            Assert.Empty(debugger.Output);

            Click(window, checkbox);
            Assert.False(debugger.CopyWorkspaceBreakpoints);
            Click(window, Button(window, "OwnedDebugLaunch"));
            await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.Location.Contains(":1:", StringComparison.Ordinal));
            Assert.True(owner.IsBusy);
            Assert.False(checkbox.IsEffectivelyVisible);
            Click(window, Button(window, "OwnedDebugContinue"));
            await UiTestHost.WaitForAsync(() => debugger.Status == "Completed");
            Assert.Contains("workspace breakpoint", debugger.Output);
            Assert.Contains("tail", debugger.Output);
            Assert.True(owner.IsBusy);
        }
        finally
        {
            await File.WriteAllTextAsync(files.ReleasePath, string.Empty, token);
            await running.WaitAsync(token);
        }
    }

    private static Task ToggleLineAsync(MainWindowViewModel vm, int line)
    {
        vm.SelectedDocument!.CaretLine = line;
        return vm.ToggleBreakpointCommand.ExecuteAsync(null);
    }

    [AvaloniaFact]
    public async Task ReopenedExactProfileCopiesVerifiedTraceAndLineBreakpointsIntoPrivateLaunch()
    {
        using var files = new ScriptFile("$reading = 'Relay 07'\n'captured'\n'private stop'\n'done'\n");
        var profile = Path.Combine(Path.GetDirectoryName(files.Path)!, "profile");
        var ct = TestContext.Current.CancellationToken;
        await using (var initial = await UiTestHost.LaunchMainWindowAsync(profile, persistBreakpoints: true))
        {
            var vm = initial.ViewModel;
            var owner = Assert.Single(vm.Runspaces);
            await vm.OpenDocumentFromPathAsync(files.Path, ct);
            await ToggleLineAsync(vm, 2);
            Assert.Null(await vm.ApplyBreakpointTracepointAsync(owner, Assert.Single(owner.Breakpoints),
                new("Station health", ["reading"])));
            await ToggleLineAsync(vm, 3);
            await vm.FlushProfileWritesAsync();
            var store = initial.Host.Services.GetRequiredService<IBreakpointWorkspaceStore>();
            var saved = await store.LoadAsync(profile, ct);
            Assert.Equal(2, saved.Count);
            Assert.All(saved, point => Assert.True(point.Anchor!.VerifiedForPrivateLaunch));
        }

        await using var reopened = await UiTestHost.LaunchMainWindowAsync(profile, persistBreakpoints: true);
        var workbench = reopened.ViewModel;
        var restored = Assert.Single(workbench.Runspaces);
        Assert.Equal(new[] { 2, 3 }, restored.Breakpoints.Select(row => row.Line));
        await workbench.OpenDocumentFromPathAsync(files.Path, ct);
        var (window, debugger) = OpenOwned(reopened.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        Click(window, window.FindControl<CheckBox>("OwnedDebugCopyTracepoints")!);
        Click(window, Button(window, "OwnedDebugLaunch"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        var entry = debugger.StopId;
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.CanReplace || (debugger.CanResume && debugger.StopId != entry));
        Assert.True(debugger.CanResume, $"Expected private line 3 stop after reopening; debugger was {debugger.Status}.");
        Assert.Contains(":3:", debugger.Location);
        var hit = Assert.Single(debugger.TraceCaptures);
        Assert.Equal((2, "Station health", "Relay 07"), (hit.Line, hit.Description, Assert.Single(hit.Values).DisplayValue));
        Assert.Empty(restored.TraceCaptures);
        Assert.All(restored.Session.GetBreakpointSnapshot(), point => Assert.Equal(0, point.HitCount));
        Click(window, window.FindControl<ToggleButton>("OwnedDebugTraceToggle")!);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-restored-trace-640x480.png", reopened.ContentRoot)));
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed" && debugger.Output.Contains("done"));

        Click(window, Button(window, "OwnedDebugRestart"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.Location.Contains(":1:"));
        Assert.Empty(debugger.TraceCaptures);
        Assert.Empty(debugger.Output);
        Assert.Null(debugger.SelectedTraceCapture);
        Assert.True(debugger.IsTracePaneOpen);
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.Location.Contains(":3:"));
        var fresh = Assert.Single(debugger.TraceCaptures);
        Assert.NotSame(hit, fresh);
        Assert.Equal((1, 2, "Station health"), (fresh.Number, fresh.Line, fresh.Description));
        Assert.Empty(restored.TraceCaptures);
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed");
    }

    [AvaloniaTheory]
    [InlineData("same-line edit")]
    [InlineData("relocated")]
    [InlineData("legacy")]
    public async Task UnverifiedBreakpointProfileIsNotPromotedEvenAfterAnotherRestart(string scenario)
    {
        const string source = "'entry'\n'private target'\n'done'\n";
        using var files = new ScriptFile(source);
        var profile = Path.Combine(Path.GetDirectoryName(files.Path)!, "profile");
        var ct = TestContext.Current.CancellationToken;
        await using (var initial = await UiTestHost.LaunchMainWindowAsync(profile, persistBreakpoints: true))
        {
            var vm = initial.ViewModel;
            await vm.OpenDocumentFromPathAsync(files.Path, ct);
            await ToggleLineAsync(vm, 2);
            await vm.FlushProfileWritesAsync();
            if (scenario == "legacy")
            {
                var store = initial.Host.Services.GetRequiredService<IBreakpointWorkspaceStore>();
                var saved = Assert.Single(await store.LoadAsync(profile, ct));
                await store.SaveAsync(profile, [saved with { Anchor = saved.Anchor! with { VerifiedForPrivateLaunch = false } }], ct);
            }
        }

        var changed = scenario switch
        {
            "relocated" => "# external insertion\n" + source,
            "same-line edit" => source.Replace("'entry'", "'updated entry'", StringComparison.Ordinal),
            _ => source
        };
        await File.WriteAllTextAsync(files.Path, changed, ct);
        for (var launch = 0; launch < 2; launch++)
        {
            await using var reopened = await UiTestHost.LaunchMainWindowAsync(profile, persistBreakpoints: true);
            var vm = reopened.ViewModel;
            var owner = Assert.Single(vm.Runspaces);
            var point = Assert.Single(owner.Breakpoints);
            Assert.Equal(scenario == "relocated" ? 3 : 2, point.Line);
            Assert.False(point.IsUnbound);
            await vm.OpenDocumentFromPathAsync(files.Path, ct);
            var (window, debugger) = OpenOwned(reopened.Window);
            Click(window, Button(window, "OwnedDebugLaunch"));
            await UiTestHost.WaitForAsync(() => debugger.CanResume);
            var entry = debugger.StopId;
            Click(window, Button(window, "OwnedDebugContinue"));
            await UiTestHost.WaitForAsync(() => debugger.CanReplace || (debugger.CanResume && debugger.StopId != entry));
            Assert.Equal("Completed", debugger.Status);
            Assert.Contains("private target", debugger.Output);
            Assert.Equal(0, Assert.Single(owner.Session.GetBreakpointSnapshot()).HitCount);
            await vm.FlushProfileWritesAsync();
            var store = reopened.Host.Services.GetRequiredService<IBreakpointWorkspaceStore>();
            var saved = Assert.Single(await store.LoadAsync(profile, ct));
            Assert.False(saved.Anchor!.VerifiedForPrivateLaunch);
        }
    }

    [AvaloniaFact]
    public async Task VerifiedTraceOptInStreamsPrivateCapturesAndDetachKeepsOnlyEarlierHits()
    {
        using var files = new ScriptFile("""
            'entry'
            1, 2, 3 | ForEach-Object {
                $wide = 'x' * 600; $visitLabel = if ($_ -eq 2) { 'summit-only' } else { 'other visit' }
                Write-Error 'ignored' -ErrorAction Ignore
                "pipeline $_"
                $null = $_
                $null = $wide
            }
            'owned tail'
            """);
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var owner = Assert.Single(vm.Runspaces);
        await vm.OpenDocumentFromPathAsync(files.Path, token);
        await ToggleLineAsync(vm, 5);
        await ToggleLineAsync(vm, 7);
        var points = owner.Session.GetBreakpointSnapshot().ToDictionary(point => point.Line);
        string[] names = ["$PSItem", "$_", "$?", "wide", "missing", "visitLabel"];
        Assert.True(await owner.Session.SetLineBreakpointTracepointAsync(points[5].Id, new("literal $PSItem", names), token));
        Assert.True(await owner.Session.SetLineBreakpointPolicyAsync(points[7].Id, null, new(BreakpointHitMode.Exactly, 2), token));
        var path = files.Path.Replace("'", "''", StringComparison.Ordinal);
        owner.CommandText = $"Set-PSBreakpoint -Script '{path}' -Line 6 -Action {{ throw 'foreign action ran' }} | Out-Null; 'ordinary output'";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !owner.IsBusy && owner.ResultRows.OfType<string>().Contains("ordinary output"));
        Assert.True(Assert.Single(owner.Session.GetBreakpointSnapshot(), point => point.Line == 6).HasCustomAction);
        var ordinaryTranscript = owner.ConsoleTranscript;
        var ordinaryResults = owner.ResultRows.ToArray();

        foreach (var optIn in new[] { false, true })
        {
            var (window, debugger) = OpenOwned(shell.Window);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            var traceOption = window.FindControl<CheckBox>("OwnedDebugCopyTracepoints")!;
            var traceToggle = window.FindControl<ToggleButton>("OwnedDebugTraceToggle")!;
            Assert.True(traceOption.IsEffectivelyVisible && traceOption.IsEffectivelyEnabled);
            Assert.False(traceOption.IsChecked == true);
            if (optIn)
            {
                Assert.True(traceOption.Focus());
                Press(window, Key.Space, PhysicalKey.Space);
                Assert.True(debugger.CopyWorkspaceTracepoints);
            }
            else
            {
                var copyBreakpoints = window.FindControl<CheckBox>("OwnedDebugCopyBreakpoints")!;
                Click(window, traceOption);
                Click(window, copyBreakpoints);
                Assert.False(traceOption.IsEffectivelyEnabled);
                Click(window, copyBreakpoints);
                Assert.False(traceOption.IsChecked == true);
            }

            Click(window, Button(window, "OwnedDebugLaunch"));
            await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.Location.Contains(":1:", StringComparison.Ordinal));
            Assert.Equal(optIn, traceToggle.IsEffectivelyVisible);
            var entry = debugger.StopId;
            Click(window, Button(window, "OwnedDebugContinue"));
            await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != entry);
            Assert.Contains(":7:", debugger.Location);
            Assert.Contains("hit 2, rule: exactly 2", debugger.Notice);
            Assert.Contains("pipeline 2", debugger.Output);
            Assert.DoesNotContain("pipeline 3", debugger.Output);
            Assert.DoesNotContain("foreign action ran", debugger.Output);
            Assert.DoesNotContain("literal $PSItem", debugger.Output);
            var stop = debugger.StopId;

            if (optIn)
            {
                Assert.Equal("Trace (2)", traceToggle.Content);
                Assert.Equal(new Size(640, 480), window.ClientSize);
                Assert.Equal(new[] { 1, 2 }, debugger.TraceCaptures.Select(row => row.Number));
                Assert.All(debugger.TraceCaptures, hit =>
                {
                    Assert.Equal((files.Path, 5, "literal $PSItem"), (hit.Path, hit.Line, hit.Description));
                    Assert.EndsWith($"owned visit {hit.Number}", hit.HitDetails);
                    Assert.Equal(names, hit.Values.Select(value => value.Name));
                    Assert.Equal(new[] { hit.Number.ToString(), hit.Number.ToString(), "False", new string('x', 512), "<unavailable>",
                            hit.Number == 2 ? "summit-only" : "other visit" },
                        hit.Values.Select(value => value.DisplayValue));
                });

                Assert.True(traceToggle.Focus());
                Press(window, Key.Space, PhysicalKey.Space);
                var hits = window.FindControl<DataGrid>("OwnedDebugTraceHits")!;
                var values = window.FindControl<DataGrid>("OwnedDebugTraceValues")!;
                await UiTestHost.WaitForAsync(() => hits.IsEffectivelyVisible && values.IsEffectivelyVisible);
                Press(window, Key.F, PhysicalKey.F, RawInputModifiers.Control);
                Assert.True(window.FindControl<TextBox>("OwnedDebugTraceFilter")!.IsFocused);
                Press(window, Key.Down, PhysicalKey.ArrowDown);
                Assert.True(hits.IsKeyboardFocusWithin);
                Press(window, Key.Down, PhysicalKey.ArrowDown);
                await UiTestHost.WaitForAsync(() => ReferenceEquals(hits.SelectedItem, debugger.TraceCaptures[1]) &&
                    ReferenceEquals(values.ItemsSource, debugger.TraceCaptures[1].Values));
                Assert.Equal(stop, debugger.StopId);
                Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Control);
                Assert.Contains("owned visit 2", await window.Clipboard!.TryGetTextAsync());
                Press(window, Key.Tab, PhysicalKey.Tab);
                Assert.True(values.IsKeyboardFocusWithin);
                values.SelectedItem = debugger.TraceCaptures[1].Values[3];
                Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Control);
                Assert.Equal(new string('x', 512), await window.Clipboard!.TryGetTextAsync());
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-trace-captures-640x480.png", shell.ContentRoot)));

                Press(window, Key.F, PhysicalKey.F, RawInputModifiers.Control);
                window.KeyTextInput("visitLabel summit-only");
                await UiTestHost.WaitForAsync(() => hits.ItemsSource!.Cast<object>().SequenceEqual([debugger.TraceCaptures[1]]));
                Assert.Same(debugger.TraceCaptures[1], hits.SelectedItem);
                Assert.Equal(stop, debugger.StopId);
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-trace-filter-paused-640x480.png", shell.ContentRoot)));
            }
            else
            {
                Assert.Empty(debugger.TraceCaptures);
            }

            Click(window, Button(window, "OwnedDebugDetach"));
            await UiTestHost.WaitForAsync(() => debugger.CanReplace && debugger.Status == "Completed" &&
                debugger.Output.Contains("owned tail", StringComparison.Ordinal));
            Assert.Contains("pipeline 3", debugger.Output);
            Assert.Equal(optIn ? 2 : 0, debugger.TraceCaptures.Count);
            if (optIn)
            {
                Assert.Same(debugger.TraceCaptures[1], debugger.SelectedTraceCapture);
                Assert.True(debugger.IsTracePaneOpen);
            }
            Assert.Empty(owner.TraceCaptures);
            Assert.False(owner.IsDebuggerStopped);
            Assert.Equal(ordinaryTranscript, owner.ConsoleTranscript);
            Assert.Equal(ordinaryResults, owner.ResultRows);
            Assert.All(owner.Session.GetBreakpointSnapshot(), point => Assert.Equal(0, point.HitCount));
        }
    }

    [AvaloniaFact]
    public async Task OwnedTracePaneShowsVerifiedEntryAndStepVisitsWithBeforeLineValues()
    {
        using var files = new ScriptFile("$reading = 'before'\n$reading = 'after'\n$reading\n");
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var owner = Assert.Single(vm.Runspaces);
        owner.TraceFilter = "workbench only";
        await vm.OpenDocumentFromPathAsync(files.Path, token);
        await ToggleLineAsync(vm, 1);
        await ToggleLineAsync(vm, 2);
        foreach (var point in owner.Session.GetBreakpointSnapshot())
        {
            Assert.True(await owner.Session.SetLineBreakpointTracepointAsync(point.Id,
                new(point.Line == 1 ? "initial reading" : "assignment marker", ["reading"]), token));
        }
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        Click(window, window.FindControl<CheckBox>("OwnedDebugCopyTracepoints")!);
        Click(window, Button(window, "OwnedDebugLaunch"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.Location.Contains(":1:", StringComparison.Ordinal));
        Assert.Empty(debugger.TraceCaptures);
        var entry = debugger.StopId;
        var traceToggle = window.FindControl<ToggleButton>("OwnedDebugTraceToggle")!;
        Assert.True(traceToggle.Focus());
        Press(window, Key.Space, PhysicalKey.Space);
        var filter = window.FindControl<TextBox>("OwnedDebugTraceFilter")!;
        Assert.NotNull(filter);
        Press(window, Key.F, PhysicalKey.F, RawInputModifiers.Control);
        Assert.True(filter.IsFocused);
        window.KeyTextInput("READING before");

        Click(window, Button(window, "OwnedDebugStepInto"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != entry &&
            debugger.Location.Contains(":2:", StringComparison.Ordinal));
        var initial = Assert.Single(debugger.TraceCaptures);
        Assert.Equal(1, initial.Line);
        Assert.False(Assert.Single(initial.Values).IsAvailable);
        Assert.Null(debugger.SelectedTraceCapture);
        await UiTestHost.WaitForAsync(() => window.FindControl<TextBlock>("OwnedDebugEmptyTrace") is
            { IsEffectivelyVisible: true, Text: "No trace captures match the filter." });
        var localsFilter = window.FindControl<TextBox>("OwnedDebugLocalsFilter")!;
        Assert.True(localsFilter.Focus());
        Press(window, Key.F, PhysicalKey.F, RawInputModifiers.Control);
        Assert.True(localsFilter.IsFocused);
        Assert.Equal("READING before", filter.Text);

        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.CanReplace && debugger.Status == "Completed");
        Assert.Equal(new[] { 1, 2 }, debugger.TraceCaptures.Select(row => row.Line));
        Assert.Equal("before", Assert.Single(debugger.TraceCaptures[1].Values).DisplayValue);
        Assert.Contains("after", debugger.Output);
        Assert.DoesNotContain("assignment marker", debugger.Output);
        Assert.Empty(owner.TraceCaptures);
        Assert.Equal("workbench only", owner.TraceFilter);
        Assert.Equal(new Size(640, 480), window.ClientSize);
        var hits = window.FindControl<DataGrid>("OwnedDebugTraceHits")!;
        var values = window.FindControl<DataGrid>("OwnedDebugTraceValues")!;
        await UiTestHost.WaitForAsync(() => hits.IsEffectivelyVisible &&
            hits.ItemsSource!.Cast<object>().SequenceEqual([debugger.TraceCaptures[1]]));
        Assert.Null(hits.SelectedItem);
        Assert.False(values.IsEffectivelyVisible);
        var filterCount = window.FindControl<TextBlock>("OwnedDebugTraceFilterCount")!;
        var filterClear = Button(window, "OwnedDebugTraceFilterClear");
        var inputBounds = new Rect(filter.Bounds.Size);
        var countBounds = new Rect(filterCount.TranslatePoint(default, filter)!.Value, filterCount.Bounds.Size);
        var clearBounds = new Rect(filterClear.TranslatePoint(default, filter)!.Value, filterClear.Bounds.Size);
        Assert.True(filterCount.IsEffectivelyVisible && filterClear.IsEffectivelyVisible);
        Assert.True(inputBounds.Contains(countBounds) && inputBounds.Contains(clearBounds));
        Assert.True(countBounds.Right < clearBounds.Left);
        Assert.True((filter.TranslatePoint(default, traceToggle)?.X ?? 1) + filter.Bounds.Width <= 0);
        Assert.InRange(filter.Bounds.Width, 84, 300);
        Assert.True(traceToggle.Focus());
        Press(window, Key.F, PhysicalKey.F, RawInputModifiers.Control);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        await UiTestHost.WaitForAsync(() => hits.IsKeyboardFocusWithin && ReferenceEquals(hits.SelectedItem, debugger.TraceCaptures[1]) &&
            ReferenceEquals(values.ItemsSource, debugger.TraceCaptures[1].Values));
        Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Control);
        Assert.Contains("Value: before", await window.Clipboard!.TryGetTextAsync());
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-trace-filter-640x480.png", shell.ContentRoot)));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-trace-step-640x480.png", shell.ContentRoot)));

        Press(window, Key.F, PhysicalKey.F, RawInputModifiers.Control);
        window.KeyTextInput("after");
        await UiTestHost.WaitForAsync(() => !values.IsEffectivelyVisible && debugger.SelectedTraceCapture is null);
        Assert.True(filterClear.Focus());
        Press(window, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => hits.ItemsSource!.Cast<object>().Count() == 2 &&
            filter.IsFocused && !filterClear.IsEffectivelyVisible);
        Assert.Null(hits.SelectedItem);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(hits.SelectedItem, initial));
    }

    [AvaloniaFact]
    public async Task TraceOptInDoesNotCopyAReplacedStatementUntilExplicitRebind()
    {
        const string original = "$reading = 'captured'\n'old statement'\n'owned tail'\n";
        using var files = new ScriptFile(original);
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var owner = Assert.Single(vm.Runspaces);
        await vm.OpenDocumentFromPathAsync(files.Path, token);
        await ToggleLineAsync(vm, 2);
        var point = Assert.Single(owner.Breakpoints);
        Assert.True(await owner.Session.SetLineBreakpointTracepointAsync(point.Id, new("verified trace", ["reading"]), token));
        await File.WriteAllTextAsync(files.Path, original.Replace("old statement", "new statement", StringComparison.Ordinal), token);
        await vm.RevertSelectedDocumentCommand.ExecuteAsync(null);
        Assert.Same(point, Assert.Single(owner.Breakpoints));
        Assert.True(point.CanRebindSource);

        foreach (var rebound in new[] { false, true })
        {
            if (rebound)
            {
                vm.SelectedDocument!.CaretLine = 2;
                await vm.RebindSourceBreakpointAtCaretAsync(owner, point);
                Assert.False(point.IsUnbound);
            }

            var (window, debugger) = OpenOwned(shell.Window);
            Click(window, window.FindControl<CheckBox>("OwnedDebugCopyTracepoints")!);
            Click(window, Button(window, "OwnedDebugLaunch"));
            await UiTestHost.WaitForAsync(() => debugger.CanResume);
            Click(window, window.FindControl<ToggleButton>("OwnedDebugTraceToggle")!);
            Assert.Equal(rebound ? "No captured hits yet." : "No verified tracepoints copied.",
                window.FindControl<TextBlock>("OwnedDebugEmptyTrace")!.Text);
            Click(window, Button(window, "OwnedDebugContinue"));
            await UiTestHost.WaitForAsync(() => debugger.CanReplace && debugger.Status == "Completed");
            Assert.Contains("new statement", debugger.Output);
            if (rebound)
            {
                var trace = Assert.Single(debugger.TraceCaptures);
                Assert.Equal((files.Path, 2, "captured"), (trace.Path, trace.Line, Assert.Single(trace.Values).DisplayValue));
            }
            else
            {
                Assert.Empty(debugger.TraceCaptures);
            }
        }
        Assert.Empty(owner.TraceCaptures);
        Assert.Equal(0, Assert.Single(owner.Session.GetBreakpointSnapshot()).HitCount);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReviewedLaunchRevalidatesTheOrderedTypedTracePlan(bool reorderDuringReview)
    {
        using var files = new ScriptFile("$a = 4\n$b = 2\n$null = $a\n'conditional target'\n");
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var owner = Assert.Single(vm.Runspaces);
        await vm.OpenDocumentFromPathAsync(files.Path, token);
        await ToggleLineAsync(vm, 3);
        await ToggleLineAsync(vm, 4);
        var points = owner.Session.GetBreakpointSnapshot().ToDictionary(point => point.Line);
        Assert.True(await owner.Session.SetLineBreakpointTracepointAsync(points[3].Id, new("exact order", ["a", "b"]), token));
        Assert.True(await owner.Session.SetLineBreakpointConditionAsync(points[4].Id, "$a -eq 4", token));

        var (window, debugger) = OpenOwned(shell.Window);
        Click(window, window.FindControl<CheckBox>("OwnedDebugCopyTracepoints")!);
        Click(window, window.FindControl<CheckBox>("OwnedDebugReviewConditions")!);
        Click(window, Button(window, "OwnedDebugLaunch"));
        await UiTestHost.WaitForAsync(() => debugger.IsReviewingConditions);
        if (reorderDuringReview)
        {
            Assert.True(await owner.Session.SetLineBreakpointTracepointAsync(points[3].Id, new("exact order", ["b", "a"]), token));
        }

        Click(window, Button(window, "OwnedDebugApproveConditions"));
        if (reorderDuringReview)
        {
            await UiTestHost.WaitForAsync(() => debugger.CanLaunch && debugger.Status == "Review expired");
            Assert.Null(debugger.StopId);
            Assert.Empty(debugger.TraceCaptures);
            Assert.False(debugger.CanShowTracePane);
            return;
        }

        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        var entry = debugger.StopId;
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != entry);
        Assert.Contains(":4:", debugger.Location);
        var capture = Assert.Single(debugger.TraceCaptures);
        Assert.Equal(new[] { "a", "b" }, capture.Values.Select(value => value.Name));
        Assert.Equal(new[] { "4", "2" }, capture.Values.Select(value => value.DisplayValue));
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed");
    }

    private static (OwnedScriptDebuggerWindow Window, OwnedScriptDebuggerViewModel Debugger) OpenOwned(MainWindow window)
    {
        Open(window, "StartOwnedScriptDebuggerMenuItem");
        var owned = Assert.Single(window.OwnedWindows.OfType<OwnedScriptDebuggerWindow>());
        return (owned, Assert.IsType<OwnedScriptDebuggerViewModel>(owned.DataContext));
    }

    [AvaloniaFact]
    public async Task KeyboardCallerInspectionUsesCapturedLocalsWithoutChangingTheOwnedExecutionFrame()
    {
        var callerStatement = "    Invoke-PsaOwnedLeaf # " + new string(' ', 105) + "far-right-sentinel";
        using var files = new ScriptFile($$"""
            function Invoke-PsaOwnedLeaf {
                $label = 'leaf-scope'
                Write-Output 'leaf-statement'
                Write-Output 'leaf-next'
            }
            function Invoke-PsaOwnedCaller {
                $label = 'caller-scope'
            {{callerStatement}}
                Write-Output 'caller-tail'
            }
            Invoke-PsaOwnedCaller
            """);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, TestContext.Current.CancellationToken);
        await ToggleLineAsync(shell.ViewModel, 3);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var stack = window.FindControl<DataGrid>("OwnedDebugFrames")!;
        var source = window.FindControl<OwnedCapturedSourceEditor>("OwnedDebugSource")!;
        var grid = window.FindControl<DataGrid>("OwnedDebugLocals")!;
        var execution = window.FindControl<TextBlock>("OwnedDebugExecutionLocation")!;
        var inspection = window.FindControl<TextBlock>("OwnedDebugInspectedLocation")!;
        var launch = Button(window, "OwnedDebugLaunch");
        await UiTestHost.WaitForAsync(() => launch.Bounds.Width > 0);
        Click(window, launch);
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        var entry = debugger.StopId;
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != entry);
        var stopped = debugger.StopId;
        var location = debugger.Location;
        Assert.Contains(":3:", location);
        Assert.Contains("leaf-scope", ReadLabel());
        var active = Assert.Single(debugger.Frames, frame => frame.Name == "> Invoke-PsaOwnedLeaf");
        var caller = Assert.Single(debugger.Frames, frame => frame.Name == "Invoke-PsaOwnedCaller");
        Assert.Same(active, debugger.SelectedFrame);
        Assert.False(inspection.IsEffectivelyVisible);
        Assert.Equal(new Size(640, 480), window.ClientSize);
        Assert.True(source.IsReadOnly);
        Assert.Same(PowerShellSyntaxHighlighting.GetDefinition(), source.SyntaxHighlighting);
        Assert.Same(active.Excerpt, source.Excerpt);
        Assert.True(source.Excerpt!.IsExecution);
        Assert.Equal(3, source.Excerpt.MarkedLine);
        DataGridRow? activeRow = null;
        await UiTestHost.WaitForAsync(() => (activeRow = stack.GetVisualDescendants().OfType<DataGridRow>()
            .SingleOrDefault(row => ReferenceEquals(row.DataContext, active) && row.Bounds.Height > 0)) is not null);
        Click(window, activeRow!);
        Assert.Same(active, stack.SelectedItem);
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(stack.SelectedItem, caller));
        Assert.True(stack.IsKeyboardFocusWithin);
        Assert.Contains("caller-scope", ReadLabel());
        Assert.Same(caller.Excerpt, source.Excerpt);
        Assert.False(source.Excerpt!.IsExecution);
        Assert.Equal(6, source.Excerpt.FirstLine);
        Assert.Equal(8, source.Excerpt.MarkedLine);
        Assert.Equal(callerStatement, source.Document.GetText(source.Document.GetLineByNumber(3)));
        Assert.Equal(location, execution.Text);
        Assert.Equal($"Execution: {location}", Avalonia.Automation.AutomationProperties.GetName(execution));
        Assert.Equal($"Caller: {Path.GetFileName(files.Path)}:8", inspection.Text);
        Assert.True(inspection.IsEffectivelyVisible);
        Assert.Equal(stopped, debugger.StopId);
        Assert.Equal(location, debugger.Location);
        Assert.DoesNotContain("leaf-statement", debugger.Output);
        await window.Clipboard!.SetTextAsync("before frame copy");
        Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Meta);
        var copiedFrame = await window.Clipboard!.TryGetTextAsync();
        Assert.Contains($"Frame: #{caller.Index} Invoke-PsaOwnedCaller", copiedFrame);
        Assert.Contains($"Source: {files.Path}", copiedFrame);
        Assert.Contains("Line: 8", copiedFrame);
        Assert.Equal(stopped, debugger.StopId);
        var name = UiTestHost.FindRequiredDescendant<TextBlock>(activeRow!, "OwnedFrameName");
        var stackLocation = UiTestHost.FindRequiredDescendant<TextBlock>(activeRow!, "OwnedFrameSource");
        var badge = UiTestHost.FindRequiredDescendant<Border>(activeRow!, "OwnedFrameExecutionBadge");
        Assert.True(badge.IsEffectivelyVisible);
        Assert.Equal($"#{active.Index} Invoke-PsaOwnedLeaf", name.Text);
        Assert.Equal($"{Path.GetFileName(files.Path)}:3", stackLocation.Text);
        var nameBounds = new Rect(name.TranslatePoint(default, window)!.Value, name.Bounds.Size);
        var sourceBounds = new Rect(stackLocation.TranslatePoint(default, window)!.Value, stackLocation.Bounds.Size);
        Assert.True(nameBounds.Bottom <= sourceBounds.Top);

        Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
        var trace = await window.Clipboard!.TryGetTextAsync();
        Assert.StartsWith($"Execution{Environment.NewLine}Frame: #{active.Index} Invoke-PsaOwnedLeaf", trace);
        Assert.Contains($"Caller{Environment.NewLine}Frame: #{caller.Index} Invoke-PsaOwnedCaller", trace);
        Assert.Equal(debugger.Frames.Count, trace!.Split(Environment.NewLine).Count(line => line.StartsWith("Frame: #", StringComparison.Ordinal)));
        Assert.Same(caller, debugger.SelectedFrame);
        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.True(source.TextArea.IsFocused);
        Assert.Same(caller.Excerpt, source.Excerpt);
        Assert.Equal(caller.Column, source.TextArea.Caret.Column);
        Assert.Equal(stopped, debugger.StopId);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-captured-source-caller-640x480.png", shell.ContentRoot)));

        var output = window.FindControl<TextBox>("OwnedDebugOutput")!;
        Assert.True(output.Focus());
        Press(window, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.True(source.TextArea.IsFocused);
        var scroll = Assert.Single(source.GetVisualDescendants().OfType<ScrollViewer>());
        Assert.True(scroll.Extent.Width > scroll.Viewport.Width);
        var gutter = Assert.Single(source.TextArea.LeftMargins.OfType<LineNumberMargin>());
        var gutterOrigin = gutter.TranslatePoint(default, window);
        Assert.NotNull(gutterOrigin);
        Press(window, Key.End, PhysicalKey.End);
        await UiTestHost.WaitForAsync(() => scroll.Offset.X > 0);
        Assert.Equal(gutterOrigin, gutter.TranslatePoint(default, window));
        Assert.Equal(callerStatement.Length + 1, source.TextArea.Caret.Column);
        // AvaloniaEdit's routed editing commands use the host OS modifier, not headless platform settings.
        var editorModifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        Press(window, Key.A, PhysicalKey.A, editorModifier);
        Assert.Equal(source.Text, source.TextArea.Selection.GetText());
        var clipboard = window.Clipboard!;
        await clipboard.SetTextAsync("unchanged");
        Press(window, Key.C, PhysicalKey.C, editorModifier);
        var copied = await clipboard.TryGetTextAsync();
        var expected = string.Join('\n', "function Invoke-PsaOwnedCaller {", "    $label = 'caller-scope'",
            callerStatement, "    Write-Output 'caller-tail'", "}");
        Assert.Equal(expected, copied?.ReplaceLineEndings("\n"));
        Press(window, Key.Back, PhysicalKey.Backspace);
        Assert.Equal(expected, source.Text.ReplaceLineEndings("\n"));
        Assert.True(source.TextArea.IsFocused);

        var callerRow = Assert.Single(stack.GetVisualDescendants().OfType<DataGridRow>(),
            row => ReferenceEquals(row.DataContext, caller) && row.Bounds.Height > 0);
        var modifier = window.GetPlatformSettings()!.HotkeyConfiguration.CommandModifiers == KeyModifiers.Meta
            ? RawInputModifiers.Meta : RawInputModifiers.Control;
        Click(window, callerRow, modifier);
        await UiTestHost.WaitForAsync(() => stack.SelectedItem is null && debugger.SelectedFrame is null);
        Assert.Contains("leaf-scope", ReadLabel());
        Assert.False(inspection.IsEffectivelyVisible);
        Assert.True(stack.IsKeyboardFocusWithin);
        Assert.Same(active.Excerpt, source.Excerpt);
        Assert.True(source.TextArea.Selection.IsEmpty);
        Assert.Equal(0, scroll.Offset.X);
        Click(window, callerRow);
        Assert.Same(caller, debugger.SelectedFrame);

        var callerLocal = Assert.Single(caller.Locals, local => local.Name.Equals("label", StringComparison.OrdinalIgnoreCase));
        DataGridRow? callerLocalRow = null;
        await UiTestHost.WaitForAsync(() => (callerLocalRow = grid.GetVisualDescendants().OfType<DataGridRow>()
            .SingleOrDefault(row => ReferenceEquals(row.DataContext, callerLocal) && row.Bounds.Height > 0)) is not null);
        Click(window, callerLocalRow!);
        Assert.True(grid.IsKeyboardFocusWithin);
        Assert.Same(callerLocal, grid.SelectedItem);
        var localsFilter = window.FindControl<TextBox>("OwnedDebugLocalsFilter")!;
        Assert.True(localsFilter.Focus());
        window.KeyTextInput("label");
        await UiTestHost.WaitForAsync(() => grid.ItemsSource?.Cast<OwnedScriptDebuggerViewModel.Local>().Count() == 1);
        Assert.Same(callerLocal, grid.SelectedItem);
        Assert.True(source.Bounds.Width > 0 && stack.Bounds.Width > 0 && localsFilter.Bounds.Width > 80);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-locals-live-filter-640.png", shell.ContentRoot)));
        Press(window, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(grid.ItemsSource, caller.Locals));
        Assert.True(grid.Focus());
        var outputBeforeNavigation = debugger.Output;
        Press(window, Key.Home, PhysicalKey.Home, RawInputModifiers.Alt);
        AssertRestoredExecutionFrame();
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-return-execution-640x480.png", shell.ContentRoot)));

        Click(window, callerRow);
        var goToExecution = Button(window, "OwnedDebugGoToExecution");
        await UiTestHost.WaitForAsync(() => goToExecution.IsEffectivelyVisible && goToExecution.Bounds.Width > 0);
        Assert.True(goToExecution.Bounds.Width < stack.Bounds.Width);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-go-to-execution-640x480.png", shell.ContentRoot)));
        Assert.True(goToExecution.Focus(NavigationMethod.Tab));
        Press(window, Key.Enter, PhysicalKey.Enter);
        AssertRestoredExecutionFrame();
        Assert.True(goToExecution.IsEffectivelyVisible);

        Click(window, callerRow);
        Assert.Same(caller, debugger.SelectedFrame);
        Click(window, Button(window, "OwnedDebugStepOver"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != stopped);
        Assert.Contains(":4:", debugger.Location);
        Assert.Contains("leaf-scope", ReadLabel());
        var current = Assert.IsType<OwnedScriptDebuggerViewModel.Frame>(stack.SelectedItem);
        Assert.True(current.IsActive);
        Assert.Equal(debugger.StopId, current.StopId);
        Assert.False(inspection.IsEffectivelyVisible);
        debugger.SelectedFrame = caller;
        Assert.Same(current, debugger.SelectedFrame);
        Assert.Contains("leaf-statement", debugger.Output);
        Assert.DoesNotContain("caller-tail", debugger.Output);

        string ReadLabel() => Assert.Single(grid.ItemsSource!.Cast<OwnedScriptDebuggerViewModel.Local>(),
            local => local.Name.Equals("label", StringComparison.OrdinalIgnoreCase)).Value;

        void AssertRestoredExecutionFrame()
        {
            Assert.Same(active, debugger.SelectedFrame);
            Assert.Same(active, stack.SelectedItem);
            Assert.Same(active.Excerpt, source.Excerpt);
            Assert.Same(active.Locals, grid.ItemsSource);
            Assert.Equal("leaf-scope", ReadLabel());
            Assert.True(source.TextArea.IsFocused);
            Assert.False(inspection.IsEffectivelyVisible);
            Assert.Equal(stopped, debugger.StopId);
            Assert.Equal(location, debugger.Location);
            Assert.Equal(outputBeforeNavigation, debugger.Output);
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnOwnedCallerWithoutAVerifiedEvaluationScopeStillShowsExactStoredValues(bool hasStoredValues)
    {
        using var files = new ScriptFile("'fixture'");
        var launcher = new ControlledLauncher();
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOwnedScriptDebugLauncher>(launcher));
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        debugger.Launch();
        await launcher.Launched.Task.WaitAsync(token);

        var activeLocal = new DebugVariableInfo("label", "String", "active", "active");
        var active = new DebugCallStackFrameInfo(0, "Leaf", files.Path, 1, 1, "", [activeLocal]) { HasVerifiedLocalScope = true };
        var callers = Enumerable.Range(1, 20).Select(index => new DebugCallStackFrameInfo(index, $"Caller {index}", files.Path, 2, 1, "", []));
        var caller = new DebugCallStackFrameInfo(21, "Caller", files.Path, 2, 1, "",
            hasStoredValues ? [new DebugVariableInfo("label", "String", "stored in caller", "stored in caller")] : []);
        launcher.SendStop(new DebugStopInfo(files.Path, 1, 1, "Leaf", "Leaf", 0, [], [active, .. callers, caller], [activeLocal])
            { StopId = 42 });
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.Locals.Count == 1);
        var stack = window.FindControl<DataGrid>("OwnedDebugFrames")!;
        var availability = window.FindControl<TextBlock>("OwnedDebugLocalsAvailability")!;
        var source = window.FindControl<OwnedCapturedSourceEditor>("OwnedDebugSource")!;
        var sourceUnavailable = window.FindControl<TextBlock>("OwnedDebugSourceUnavailable")!;
        var callerFrame = Assert.Single(debugger.Frames, frame => frame.Name == "Caller");
        var activeFrame = Assert.Single(debugger.Frames, frame => frame.IsActive);
        stack.SelectedItem = callerFrame;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(debugger.SelectedFrame, callerFrame) && availability.IsEffectivelyVisible);
        stack.ScrollIntoView(callerFrame, column: null);
        await UiTestHost.WaitForAsync(() => IsStackRowVisible(callerFrame) && !IsStackRowVisible(activeFrame));
        Assert.Equal(hasStoredValues ? "Stored values from this frame." : "No captured locals for this frame.", availability.Text);
        Assert.True(sourceUnavailable.IsEffectivelyVisible);
        Assert.Equal("No captured source for this frame.", sourceUnavailable.Text);
        Assert.Empty(source.Text);
        if (hasStoredValues)
        {
            Assert.Equal("stored in caller", Assert.Single(debugger.Locals).Value);
        }
        else
        {
            Assert.Empty(debugger.Locals);
        }

        Assert.True(Button(window, "OwnedDebugGoToExecution").Focus(NavigationMethod.Tab));
        Press(window, Key.Home, PhysicalKey.Home, RawInputModifiers.Alt);
        Assert.Equal(activeLocal.Name, Assert.Single(debugger.Locals).Name);
        Assert.Same(activeFrame, stack.SelectedItem);
        await UiTestHost.WaitForAsync(() => IsStackRowVisible(activeFrame));
        Assert.True(stack.IsKeyboardFocusWithin);
        Assert.True(sourceUnavailable.IsEffectivelyVisible);
        Assert.Equal(42L, debugger.StopId);
        stack.SelectedItem = callerFrame;

        launcher.SendResume(DebugResumeActionKind.Continue);
        await UiTestHost.WaitForAsync(() => debugger.StopId is null && debugger.Status == "Running");
        Assert.Null(debugger.SelectedFrame);
        Assert.Empty(debugger.Frames);
        Assert.Empty(debugger.Locals);
        Assert.Equal(string.Empty, source.Text);
        Assert.False(sourceUnavailable.IsEffectivelyVisible);
        Assert.False(availability.IsEffectivelyVisible);
        debugger.SelectedFrame = callerFrame;
        Assert.Null(debugger.SelectedFrame);

        bool IsStackRowVisible(OwnedScriptDebuggerViewModel.Frame frame)
        {
            var viewport = stack.GetVisualDescendants().OfType<DataGridRowsPresenter>().SingleOrDefault();
            return viewport is not null && stack.GetVisualDescendants().OfType<DataGridRow>().Any(row =>
                ReferenceEquals(row.DataContext, frame) && row.Bounds.Height > 0 &&
                row.TranslatePoint(default, viewport) is { Y: var top } && top >= -0.5 &&
                top + row.Bounds.Height <= viewport.Bounds.Height + 0.5);
        }
    }

    [AvaloniaFact]
    public async Task OwnedLocalsFilterAndCopyKeepTheExactStoppedFrameAndNeverRetargetSelection()
    {
        using var files = new ScriptFile("'fixture'");
        var launcher = new ControlledLauncher();
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOwnedScriptDebugLauncher>(launcher));
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        debugger.Launch();
        await launcher.Launched.Task.WaitAsync(token);

        var activeLocals = new[] { new DebugVariableInfo("station", "String", "Leaf", "Leaf"), new("port", "Int32", "12", 12) };
        var callerLocals = new[] { new DebugVariableInfo("station", "String", "Caller\nwith a second line", "Caller"),
            new("port", "Int32", "48", 48), new("status", "Boolean", "True", true) };
        var active = new DebugCallStackFrameInfo(0, "Leaf", files.Path, 1, 1, "", activeLocals) { HasVerifiedLocalScope = true };
        var caller = new DebugCallStackFrameInfo(1, "Caller", files.Path, 2, 4, "", callerLocals);
        launcher.SendStop(new DebugStopInfo(files.Path, 1, 1, "Leaf", "Leaf", 0, [], [active, caller], activeLocals) { StopId = 43 });
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.Locals.Count == 2);

        var filter = UiTestHost.FindRequiredDescendant<TextBox>(window, "OwnedDebugLocalsFilter");
        var count = UiTestHost.FindRequiredDescendant<TextBlock>(window, "OwnedDebugLocalsCount");
        var stack = window.FindControl<DataGrid>("OwnedDebugFrames")!;
        var grid = window.FindControl<DataGrid>("OwnedDebugLocals")!;
        var frame = Assert.Single(debugger.Frames, item => item.Name == "Caller");
        stack.SelectedItem = frame;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(debugger.SelectedFrame, frame) && grid.ItemsSource?.Cast<object>().Count() == 3);
        Assert.True(filter.Focus());
        window.KeyTextInput("$statIOn");
        await UiTestHost.WaitForAsync(() => GridRows().Length == 1 && count.Text == "1 of 3");
        var station = Assert.Single(GridRows());
        Assert.Same(frame.Locals[0], station);
        Assert.Null(grid.SelectedItem);
        var stationRow = Assert.Single(grid.GetVisualDescendants().OfType<DataGridRow>(), row => ReferenceEquals(row.DataContext, station));
        Click(window, stationRow);
        Assert.Same(station, grid.SelectedItem);
        Assert.True(grid.IsKeyboardFocusWithin);
        var clipboard = window.Clipboard!;
        await clipboard.SetTextAsync("before");
        Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Control);
        var copied = await clipboard.TryGetTextAsync();
        Assert.Contains("Name: station", copied);
        Assert.Contains("Value: Caller\nwith a second line", copied);
        Assert.Contains("Frame: #1 Caller", copied);
        Assert.Contains($"Source: {files.Path}", copied);
        Assert.Contains("Column: 4", copied);
        Assert.Equal(43L, debugger.StopId);
        Assert.Same(frame, debugger.SelectedFrame);
        Assert.Empty(debugger.Output);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-locals-filter-640.png", shell.ContentRoot)));

        Assert.True(filter.Focus());
        filter.SelectAll();
        window.KeyTextInput("String");
        await UiTestHost.WaitForAsync(() => GridRows() is [{ Name: "station" }]);
        Assert.Same(station, grid.SelectedItem);
        filter.SelectAll();
        window.KeyTextInput("Int32");
        await UiTestHost.WaitForAsync(() => GridRows() is [{ Name: "port" }]);
        Assert.Null(grid.SelectedItem);
        Assert.True(grid.Focus());
        await clipboard.SetTextAsync("retired");
        Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Meta);
        Assert.Equal("retired", await clipboard.TryGetTextAsync());
        Assert.True(filter.Focus());
        filter.SelectAll();
        window.KeyTextInput("absent");
        var availability = window.FindControl<TextBlock>("OwnedDebugLocalsAvailability")!;
        await UiTestHost.WaitForAsync(() => GridRows().Length == 0 && availability.Text == "No captured locals match this filter.");
        Press(window, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => GridRows().Length == 3 && string.IsNullOrEmpty(filter.Text));
        Assert.Null(grid.SelectedItem);

        launcher.SendResume(DebugResumeActionKind.Continue);
        await UiTestHost.WaitForAsync(() => debugger.StopId is null && !filter.IsEffectivelyVisible);
        Assert.Empty(GridRows());
        Assert.Equal("retired", await clipboard.TryGetTextAsync());

        OwnedScriptDebuggerViewModel.Local[] GridRows() => grid.ItemsSource?.Cast<OwnedScriptDebuggerViewModel.Local>().ToArray() ?? [];
    }

    [AvaloniaFact]
    public async Task NewStopRetainsItsLocalSelectionWhileAnEarlierStepAcknowledgementIsPending()
    {
        using var files = new ScriptFile("'fixture'");
        var launcher = new ControlledLauncher();
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOwnedScriptDebugLauncher>(launcher));
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        debugger.Launch();
        await launcher.Launched.Task.WaitAsync(token);
        SendStop(71, "before");
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId == 71);
        var grid = window.FindControl<DataGrid>("OwnedDebugLocals")!;
        var clipboard = window.Clipboard!;
        Click(window, Button(window, "OwnedDebugStepOver"));
        Assert.Equal(71L, await launcher.ResumeId.Task.WaitAsync(token));
        try
        {
            SendStop(72, "after");
            await UiTestHost.WaitForAsync(() => debugger.StopId == 72 && !debugger.CanResume);
            var current = Assert.Single(debugger.VisibleLocals);
            DataGridRow? row = null;
            await UiTestHost.WaitForAsync(() => (row = grid.GetVisualDescendants().OfType<DataGridRow>()
                .FirstOrDefault(item => item.Bounds.Height > 0 && ReferenceEquals(item.DataContext, current))) is not null);
            Click(window, row!);
            Assert.Same(current, grid.SelectedItem);
            await clipboard.SetTextAsync("untouched while acknowledgement is pending");
            Press(window, Key.Insert, PhysicalKey.Insert, RawInputModifiers.Control);
            Assert.Equal("untouched while acknowledgement is pending", await clipboard.TryGetTextAsync());
            Assert.Same(current, debugger.SelectedLocal);
        }
        finally
        {
            launcher.ResumeOutcome.TrySetResult(true);
        }

        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId == 72);
        Assert.Same(debugger.SelectedLocal, grid.SelectedItem);
        Assert.Equal("after", debugger.SelectedLocal?.Value);
        Press(window, Key.Insert, PhysicalKey.Insert, RawInputModifiers.Control);
        var capture = await clipboard.TryGetTextAsync();
        Assert.Contains("Value: after", capture);
        Assert.Contains("Stop: 72", capture);

        void SendStop(long id, string value)
        {
            var locals = new[] { new DebugVariableInfo("station", "String", value, value) };
            var active = new DebugCallStackFrameInfo(0, "StepFixture", files.Path, 1, 1, "", locals) { HasVerifiedLocalScope = true };
            launcher.SendStop(new DebugStopInfo(files.Path, 1, 1, "StepFixture", "StepFixture", 0, [], [active], locals) { StopId = id });
        }
    }

    [AvaloniaFact]
    public async Task CapturedSourceKeyboardCopyPreservesMixedEndingsAndTrailingSpaces()
    {
        const string captured = "# before  \r\n$answer = 42  \rWrite-Output $answer\n# after  ";
        using var files = new ScriptFile("'not the capture'");
        var launcher = new ControlledLauncher();
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOwnedScriptDebugLauncher>(launcher));
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var source = window.FindControl<OwnedCapturedSourceEditor>("OwnedDebugSource")!;
        debugger.Launch();
        await launcher.Launched.Task.WaitAsync(token);
        var active = new DebugCallStackFrameInfo(0, "Active", files.Path, 2, 1, "", []) { DataTips = new(captured, []) };
        launcher.SendStop(new DebugStopInfo(files.Path, 2, 1, "Active", "Active", 0, [], [active], []) { StopId = 42 });
        await UiTestHost.WaitForAsync(() => source.Text == captured);
        Assert.Equal(new Size(640, 480), window.ClientSize);
        Assert.True(window.FindControl<TextBox>("OwnedDebugOutput")!.Focus());
        Press(window, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.True(source.TextArea.IsFocused);

        var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        var clipboard = window.Clipboard!;
        Press(window, Key.End, PhysicalKey.End, RawInputModifiers.Shift);
        Press(window, Key.C, PhysicalKey.C, modifier);
        Assert.Equal("$answer = 42  ", await clipboard.TryGetTextAsync());
        Press(window, Key.A, PhysicalKey.A, modifier);
        Press(window, Key.C, PhysicalKey.C, modifier);
        Assert.Equal(captured, await clipboard.TryGetTextAsync());
        Press(window, Key.Left, PhysicalKey.ArrowLeft);
        Assert.True(source.TextArea.Selection.IsEmpty);
        await clipboard.SetTextAsync("unchanged");
        Press(window, Key.C, PhysicalKey.C, modifier);
        Assert.Equal("unchanged", await clipboard.TryGetTextAsync());
        Assert.True(source.TextArea.IsFocused);
    }

    [AvaloniaFact]
    public async Task HeldCapturedSourceGutterDoesNotRetargetAShorterFrame()
    {
        using var files = new ScriptFile("'not the capture'");
        var launcher = new ControlledLauncher();
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOwnedScriptDebugLauncher>(launcher));
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var source = window.FindControl<OwnedCapturedSourceEditor>("OwnedDebugSource")!;
        var stack = window.FindControl<DataGrid>("OwnedDebugFrames")!;
        debugger.Launch();
        await launcher.Launched.Task.WaitAsync(token);
        var active = new DebugCallStackFrameInfo(0, "Active", files.Path, 103, 1, "", [])
        {
            DataTips = new(string.Concat(Enumerable.Repeat("# preceding text\n", 100)) + "first\nsecond\nthird\nfourth\nlast", [])
        };
        var caller = new DebugCallStackFrameInfo(1, "Caller", files.Path, 1, 1, "", []) { DataTips = new("x", []) };
        launcher.SendStop(new DebugStopInfo(files.Path, 103, 1, "Active", "Active", 0, [], [active, caller], []) { StopId = 43 });
        var textView = source.TextArea.TextView;
        await UiTestHost.WaitForAsync(() => source.Excerpt?.MarkedLine == 103 && textView.VisualLinesValid && textView.GetVisualLine(5) is not null);
        var gutter = Assert.Single(source.TextArea.LeftMargins.OfType<LineNumberMargin>());
        var initialWidth = gutter.Bounds.Width;
        Assert.Equal(3, gutter.MinWidthInDigits);
        Assert.Equal(101, source.Excerpt!.FirstLine);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-captured-source-three-digit-640x480.png", shell.ContentRoot)));
        IPointer? pressed = null;
        gutter.AddHandler(InputElement.PointerPressedEvent, (_, e) => pressed = e.Pointer, RoutingStrategies.Tunnel);
        var lastLine = textView.GetVisualLine(5)!;
        var start = gutter.TranslatePoint(new Point(gutter.Bounds.Width / 2,
            lastLine.VisualTop - textView.VerticalOffset + lastLine.Height / 2), window)!.Value;
        window.MouseDown(start, MouseButton.Left);
        try
        {
            Assert.NotNull(pressed);
            Assert.Same(gutter, pressed.Captured);
            Assert.Equal("last", source.TextArea.Selection.GetText());
            Assert.True(source.TextArea.IsFocused);

            stack.SelectedItem = Assert.Single(debugger.Frames, frame => !frame.IsActive);
            await UiTestHost.WaitForAsync(() => source.Text == "x");
            Assert.Null(pressed.Captured);
            var currentGutter = Assert.Single(source.TextArea.LeftMargins.OfType<LineNumberMargin>());
            Assert.NotSame(gutter, currentGutter);
            Assert.Equal(2, currentGutter.MinWidthInDigits);
            await UiTestHost.WaitForAsync(() => textView.VisualLinesValid && currentGutter.Bounds.Width > 0);
            Assert.True(currentGutter.Bounds.Width < initialWidth);
            var next = currentGutter.TranslatePoint(new Point(currentGutter.Bounds.Width / 2, 5), window)!.Value;
            window.MouseMove(next, RawInputModifiers.LeftMouseButton);
            Assert.True(source.TextArea.Selection.IsEmpty);
            Assert.Equal(0, source.TextArea.Caret.Offset);
            Assert.True(source.TextArea.IsFocused);
        }
        finally
        {
            window.MouseUp(start, MouseButton.Left);
        }

        var replacement = Assert.Single(source.TextArea.LeftMargins.OfType<LineNumberMargin>());
        var point = replacement.TranslatePoint(new Point(replacement.Bounds.Width / 2, 5), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Assert.Equal("x", source.TextArea.Selection.GetText());
    }

    [AvaloniaFact]
    public async Task HeldCapturedSourceWordSelectionDoesNotRetargetAShorterFrame()
    {
        const string captured = "first line with padding\nsecond line with padding\nthird line with padding\nfourth line\nretiredWord";
        const string shorterCapture = "caller short";
        using var files = new ScriptFile("'not the capture'");
        var launcher = new ControlledLauncher();
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOwnedScriptDebugLauncher>(launcher));
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var source = window.FindControl<OwnedCapturedSourceEditor>("OwnedDebugSource")!;
        var stack = window.FindControl<DataGrid>("OwnedDebugFrames")!;
        debugger.Launch();
        await launcher.Launched.Task.WaitAsync(token);
        var active = new DebugCallStackFrameInfo(0, "Active", files.Path, 3, 1, "", []) { DataTips = new(captured, []) };
        var caller = new DebugCallStackFrameInfo(1, "Caller", files.Path, 1, 1, "", []) { DataTips = new(shorterCapture, []) };
        launcher.SendStop(new DebugStopInfo(files.Path, 3, 1, "Active", "Active", 0, [], [active, caller], []) { StopId = 45 });
        var textArea = source.TextArea;
        var textView = textArea.TextView;
        await UiTestHost.WaitForAsync(() => source.Text == captured && textView.VisualLinesValid && textView.GetVisualLine(5) is not null);
        Assert.Equal(new Size(640, 480), window.ClientSize);
        var wordOffset = captured.IndexOf("retiredWord", StringComparison.Ordinal);
        Assert.True(wordOffset > shorterCapture.Length);
        var retiredWordPoint = PointAt(wordOffset + 3);
        IPointer? pointer = null;
        var clickCount = 0;
        textArea.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            clickCount = e.ClickCount;
            pointer = e.Pointer;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        window.MouseDown(retiredWordPoint, MouseButton.Left);
        window.MouseUp(retiredWordPoint, MouseButton.Left);
        window.MouseDown(retiredWordPoint, MouseButton.Left);
        var releasePoint = retiredWordPoint;
        Exception? releaseError = null;
        try
        {
            Assert.Equal(2, clickCount);
            Assert.NotNull(pointer);
            Assert.Same(textArea, pointer.Captured);
            Assert.Equal("retiredWord", textArea.Selection.GetText());
            Assert.True(textArea.IsFocused);

            var callerFrame = Assert.Single(debugger.Frames, frame => !frame.IsActive);
            stack.SelectedItem = callerFrame;
            await UiTestHost.WaitForAsync(() => source.Text == shorterCapture && textView.VisualLinesValid && textView.GetVisualLine(1) is not null);
            Assert.Same(callerFrame.Excerpt, source.Excerpt);
            Assert.Equal(45L, debugger.StopId);
            var captureAfterReplacement = pointer.Captured;
            releasePoint = PointAt(3);
            var moveError = Record.Exception(() => window.MouseMove(releasePoint, RawInputModifiers.LeftMouseButton));
            Assert.Null(moveError);
            Assert.Null(captureAfterReplacement);
        }
        finally
        {
            releaseError = Record.Exception(() => window.MouseUp(releasePoint, MouseButton.Left));
            if (pointer is { } held && ReferenceEquals(held.Captured, textArea))
            {
                held.Capture(null);
            }
        }
        Assert.Null(releaseError);
        Assert.True(textArea.Selection.IsEmpty);
        Assert.Equal(0, textArea.Caret.Offset);
        Assert.True(textArea.IsFocused);

        var first = PointAt(0) + new Vector(1, 0);
        var last = PointAt("caller".Length);
        var modifiedDragError = Record.Exception(() =>
        {
            window.MouseDown(first, MouseButton.Left, RawInputModifiers.Control);
            Assert.Equal(1, clickCount);
            window.MouseMove(last, RawInputModifiers.LeftMouseButton | RawInputModifiers.Control);
            window.MouseUp(last, MouseButton.Left, RawInputModifiers.Control);
        });
        Assert.Null(modifiedDragError);
        Assert.True(textArea.Selection.IsEmpty);
        Assert.Equal(0, textArea.Caret.Offset);
        Assert.False(source.Options.EnableTextDragDrop);

        // Keep this independent from the prior click sequence in the headless pointer device.
        window.MouseDown(PointAt(9), MouseButton.Right);
        window.MouseUp(PointAt(9), MouseButton.Right);
        window.MouseDown(first, MouseButton.Left);
        Assert.Equal(1, clickCount);
        Assert.Same(textArea, pointer!.Captured);
        window.MouseMove(last, RawInputModifiers.LeftMouseButton);
        window.MouseUp(last, MouseButton.Left);
        Assert.Equal("caller", textArea.Selection.GetText());

        var newWordPoint = PointAt(9);
        window.MouseDown(newWordPoint, MouseButton.Left);
        window.MouseUp(newWordPoint, MouseButton.Left);
        window.MouseDown(newWordPoint, MouseButton.Left);
        window.MouseUp(newWordPoint, MouseButton.Left);
        Assert.Equal(2, clickCount);
        Assert.Equal("short", textArea.Selection.GetText());
        Assert.True(textArea.IsFocused);
        var clipboard = window.Clipboard!;
        await clipboard.SetTextAsync("unchanged");
        Press(window, Key.C, PhysicalKey.C, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
        Assert.Equal("short", await clipboard.TryGetTextAsync());

        Point PointAt(int offset)
        {
            var location = source.Document.GetLocation(offset);
            var position = textView.GetVisualPosition(new TextViewPosition(location), VisualYPosition.TextMiddle) - textView.ScrollOffset;
            return textView.TranslatePoint(position, window)!.Value;
        }
    }

    [AvaloniaTheory]
    [InlineData(85)]
    [InlineData(245)]
    public async Task NativeStepShowsTheExactStatementWellPastTheLeftEdge(int padding)
    {
        var line = "$first = 1;" + new string(' ', padding) + "$second = 2; Write-Output $second";
        var column = line.IndexOf("$second =", StringComparison.Ordinal) + 1;
        using var files = new ScriptFile(line);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, TestContext.Current.CancellationToken);
        Open(shell.Window, "StartOwnedScriptDebuggerMenuItem");
        var window = Assert.Single(shell.Window.OwnedWindows.OfType<OwnedScriptDebuggerWindow>());
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var debugger = Assert.IsType<OwnedScriptDebuggerViewModel>(window.DataContext);
        var source = window.FindControl<OwnedCapturedSourceEditor>("OwnedDebugSource")!;
        var textView = source.TextArea.TextView;

        Click(window, Button(window, "OwnedDebugLaunch"));
        await UiTestHost.WaitForAsync(() => debugger is { StopId: > 0, CanResume: true } && source.Excerpt is not null);
        var entry = debugger.StopId;
        Click(window, Button(window, "OwnedDebugStepOver"));
        await UiTestHost.WaitForAsync(() => debugger is { StopId: > 0, CanResume: true } && debugger.StopId != entry &&
            textView.VisualLinesValid);
        Assert.Equal((1, column), (debugger.SelectedFrame!.Line, debugger.SelectedFrame.Column));
        Assert.Contains(debugger.Locals, local => local.Name == "first" && local.Value == "1");
        Assert.DoesNotContain(debugger.Locals, local => local.Name == "second");
        Assert.Equal("Locals", window.FindControl<TextBlock>("OwnedDebugLocalsHeading")?.Text);
        Assert.Contains("$second = 2", source.Text, StringComparison.Ordinal);
        var statement = source.Text.IndexOf("$second =", StringComparison.Ordinal);
        try
        {
            await UiTestHost.WaitForAsync(StatementIsVisible);
        }
        catch (TimeoutException error)
        {
            throw new InvalidOperationException($"Column {column} did not reach the text viewport. " +
                $"x={textView.GetVisualPosition(new TextViewPosition(source.Document.GetLocation(statement)), VisualYPosition.TextMiddle).X}, " +
                $"offset={textView.HorizontalOffset}, width={textView.Bounds.Width}.", error);
        }
        Assert.False(source.TextArea.IsFocused);
        Assert.True(source.TextArea.Selection.IsEmpty);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, $"owned-source-native-column-{padding}-640.png", shell.ContentRoot)));

        textView.MakeVisible(new Rect(0, 0, 1, textView.DefaultLineHeight));
        await UiTestHost.WaitForAsync(() => !StatementIsVisible());
        source.TextArea.Caret.Offset = 0;
        Click(window, Button(window, "OwnedDebugGoToExecution"));
        await UiTestHost.WaitForAsync(() => StatementIsVisible() && source.TextArea.IsFocused);
        Assert.Equal(statement, source.TextArea.Caret.Offset);

        bool StatementIsVisible()
        {
            if (!textView.VisualLinesValid || textView.GetVisualLine(1) is null) return false;
            var start = textView.GetVisualPosition(new TextViewPosition(source.Document.GetLocation(statement)), VisualYPosition.TextMiddle);
            var end = textView.GetVisualPosition(new TextViewPosition(source.Document.GetLocation(statement + "$second".Length)),
                VisualYPosition.TextMiddle);
            return start.X - textView.HorizontalOffset >= 0 && end.X - textView.HorizontalOffset < textView.Bounds.Width;
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MenuStartsPrivateDebuggerStepsAndDetachesWithoutStoppingItsOutput(bool detachWhileRunning)
    {
        using var files = new ScriptFile("""
            $station = 'North Array'
            Write-Output "Calibrated $station"
            while (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'release.txt'))) {
                Start-Sleep -Milliseconds 20
            }
            Write-Output 'Detached tail'
            """);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, TestContext.Current.CancellationToken);
        Open(shell.Window, "StartOwnedScriptDebuggerMenuItem");
        var window = Assert.Single(shell.Window.OwnedWindows.OfType<OwnedScriptDebuggerWindow>());
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var debugger = Assert.IsType<OwnedScriptDebuggerViewModel>(window.DataContext);
        var status = window.FindControl<TextBlock>("OwnedDebugState")!;
        var source = window.FindControl<OwnedCapturedSourceEditor>("OwnedDebugSource")!;
        var output = window.FindControl<TextBox>("OwnedDebugOutput")!;
        var stack = window.FindControl<DataGrid>("OwnedDebugFrames")!;
        var locals = window.FindControl<DataGrid>("OwnedDebugLocals")!;
        Assert.Equal(files.Path, debugger.SourcePath);
        Assert.Equal("Ready to start", status.Text);
        Assert.False(Button(window, "OwnedDebugDetach").IsEnabled);

        Click(window, Button(window, "OwnedDebugLaunch"));
        await UiTestHost.WaitForAsync(() => status.Text == "Paused" && debugger.StopId is > 0);
        var entry = debugger.StopId;
        Assert.True(source.Excerpt!.IsExecution);
        Assert.Equal(1, source.Excerpt.MarkedLine);
        Assert.StartsWith("$station = 'North Array'", source.Text);
        Assert.StartsWith($"{Path.GetFileName(files.Path)}:1:", debugger.Location);

        Click(window, Button(window, "OwnedDebugStepOver"));
        await UiTestHost.WaitForAsync(() => debugger.StopId is > 0 && debugger.StopId != entry &&
            debugger.Locals.Any(local => local.Name == "station" && local.Value.Contains("North Array", StringComparison.Ordinal)));
        var paused = debugger.StopId;
        Assert.True(source.Excerpt!.IsExecution);
        Assert.Equal(2, source.Excerpt.MarkedLine);
        await UiTestHost.WaitForAsync(() => stack.GetVisualDescendants().OfType<DataGridRow>().Any(row => row.Bounds.Height > 0) &&
            locals.GetVisualDescendants().OfType<DataGridRow>().Any(row => row.Bounds.Height > 0));
        if (!detachWhileRunning)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-captured-source-execution-640x480.png", shell.ContentRoot)));
        }

        window.Close();
        await UiTestHost.WaitForAsync(() => !window.IsVisible);
        Assert.Equal(paused, debugger.StopId);
        Assert.True(shell.Window.IsVisible);
        runspace.CommandText = "Write-Output 'Workbench is independent'";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.ConsoleTranscript.Contains("Workbench is independent", StringComparison.Ordinal));
        Assert.Equal(paused, debugger.StopId);

        Open(shell.Window, "ShowOwnedScriptDebuggerMenuItem");
        await UiTestHost.WaitForAsync(() => window.IsVisible);
        Assert.Same(window, Assert.Single(shell.Window.OwnedWindows.OfType<OwnedScriptDebuggerWindow>()));
        Open(shell.Window, "StartOwnedScriptDebuggerMenuItem");
        Assert.Same(debugger, shell.ViewModel.OwnedScriptDebugger);
        if (detachWhileRunning)
        {
            Click(window, Button(window, "OwnedDebugContinue"));
            await UiTestHost.WaitForAsync(() => status.Text == "Running" && debugger.StopId is null &&
                output.Text?.Contains("Calibrated North Array", StringComparison.Ordinal) == true);
            Assert.Null(source.Excerpt);
            Assert.Empty(source.Text);
            Assert.True(source.TextArea.Selection.IsEmpty);
            Assert.False(Button(window, "OwnedDebugGoToExecution").IsEffectivelyVisible);
            Assert.True(output.Focus());
            Press(window, Key.Home, PhysicalKey.Home, RawInputModifiers.Alt);
            Assert.True(output.IsFocused);
            Assert.Null(debugger.StopId);
            Assert.True(Button(window, "OwnedDebugDetach").IsEnabled);
        }
        Click(window, Button(window, "OwnedDebugDetach"));
        await UiTestHost.WaitForAsync(() => status.Text == "Detached");
        Assert.False(Button(window, "OwnedDebugContinue").IsEnabled);
        Assert.False(Button(window, "OwnedDebugDetach").IsEnabled);
        await File.WriteAllTextAsync(files.ReleasePath, string.Empty, TestContext.Current.CancellationToken);
        await UiTestHost.WaitForAsync(() => status.Text == "Completed" && output.Text?.Contains("Detached tail") == true);
        Assert.Contains("Calibrated North Array", output.Text);
        Assert.DoesNotContain("Detached tail", runspace.ConsoleTranscript);
        Assert.Same(runspace, Assert.Single(shell.ViewModel.Runspaces));
    }

    [AvaloniaFact]
    public async Task StartRejectsUnsavedOrChangedSourceWithoutRunningIt()
    {
        const string original = "throw 'Unexpected original invocation'";
        using var files = new ScriptFile(original);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        Open(shell.Window, "StartOwnedScriptDebuggerMenuItem");
        Assert.Empty(shell.Window.OwnedWindows);
        Assert.Contains("clean, saved local", shell.ViewModel.StatusText);

        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, TestContext.Current.CancellationToken);
        Open(shell.Window, "StartOwnedScriptDebuggerMenuItem");
        var first = Assert.Single(shell.Window.OwnedWindows.OfType<OwnedScriptDebuggerWindow>());
        var document = shell.ViewModel.SelectedDocument!;
        document.Text += "\n# Changed buffer";
        Click(first, Button(first, "OwnedDebugLaunch"));
        var rejected = Assert.IsType<OwnedScriptDebuggerViewModel>(first.DataContext);
        Assert.Equal("Script changed", rejected.Status);
        Assert.Empty(rejected.Output);
        Assert.True(document.IsDirty);

        document.LoadPersistedText(original, files.Path);
        Open(shell.Window, "StartOwnedScriptDebuggerMenuItem");
        var next = Assert.Single(shell.Window.OwnedWindows.OfType<OwnedScriptDebuggerWindow>());
        Assert.NotSame(first, next);
        await File.WriteAllTextAsync(files.Path, "throw 'Unexpected replaced invocation'", TestContext.Current.CancellationToken);
        Click(next, Button(next, "OwnedDebugLaunch"));
        var debugger = Assert.IsType<OwnedScriptDebuggerViewModel>(next.DataContext);
        await UiTestHost.WaitForAsync(() => debugger.Status == "Could not verify source");
        Assert.Null(debugger.StopId);
        Assert.DoesNotContain("Unexpected replaced invocation", debugger.Output);
        Assert.Equal(original, document.Text);
    }

    [AvaloniaFact]
    public async Task LateActionsRespectTheNextStopAndOwnerDisposalCancelsTheHandle()
    {
        using var files = new ScriptFile("# fixture");
        var fake = new ControlledLauncher();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOwnedScriptDebugLauncher>(fake));
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, TestContext.Current.CancellationToken);
        var debugger = shell.ViewModel.PrepareOwnedScriptDebugger()!;
        debugger.Launch();
        await fake.Launched.Task.WaitAsync(TestContext.Current.CancellationToken);
        Assert.False(debugger.CanDetach);
        fake.SendStop(11, files.Path);
        await UiTestHost.WaitForAsync(() => debugger.StopId == 11);

        var step = debugger.ResumeAsync(DebugResumeActionKind.StepOver);
        Assert.Equal(11, await fake.ResumeId.Task.WaitAsync(TestContext.Current.CancellationToken));
        fake.SendResume(DebugResumeActionKind.StepOver);
        fake.SendStop(12, files.Path);
        await UiTestHost.WaitForAsync(() => debugger.StopId == 12);
        fake.ResumeOutcome.SetResult(true);
        await step;
        Assert.Equal(12, debugger.StopId);

        var detach = debugger.DetachAsync();
        Assert.Equal(12, await fake.DetachId.Task.WaitAsync(TestContext.Current.CancellationToken));
        fake.SendStop(13, files.Path);
        await UiTestHost.WaitForAsync(() => debugger.StopId == 13);
        fake.DetachOutcome.SetResult(false);
        await detach;
        Assert.Equal(13, debugger.StopId);
        Assert.True(debugger.CanResume);
        Assert.Equal(1, fake.DetachCalls);
        Assert.Contains("Verified stop 13", debugger.Notice);

        await shell.ViewModel.DisposeAsync();
        Assert.True(fake.OwnerToken.IsCancellationRequested);
        Assert.True(fake.IsDisposed);
        Assert.False(debugger.CanResume || debugger.CanDetach);
        Assert.Null(debugger.StopId);
        await debugger.DetachAsync();
        Assert.Equal(1, fake.DetachCalls);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DelayedPauseOrRunningDetachCannotReplaceTheNewStopNotice(bool detach)
    {
        using var files = new ScriptFile("# fixture");
        var fake = new ControlledLauncher();
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOwnedScriptDebugLauncher>(fake));
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var debugger = shell.ViewModel.PrepareOwnedScriptDebugger()!;
        debugger.Launch();
        await fake.Launched.Task.WaitAsync(token);
        fake.SendStop(21, files.Path);
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        fake.ResumeOutcome.SetResult(true);
        await debugger.ResumeAsync(DebugResumeActionKind.Continue);
        Assert.True(debugger.CanPause);
        var reply = debugger.PauseAsync();
        await fake.PauseRequested.Task.WaitAsync(token);
        if (detach)
        {
            fake.PauseOutcome.SetResult(true);
            await reply;
            Assert.Equal("Pause pending", debugger.Status);
            reply = debugger.DetachAsync();
            Assert.Null(await fake.DetachId.Task.WaitAsync(token));
        }

        fake.SendStop(new DebugStopInfo(files.Path, 2, 1, "Script", "Script", 0, [], [], [])
            { StopId = 22, WasPauseRequested = true });
        await UiTestHost.WaitForAsync(() => debugger.StopId == 22);
        if (detach)
        {
            fake.DetachOutcome.SetResult(false);
        }
        else
        {
            fake.PauseOutcome.SetResult(true);
        }
        await reply;
        Assert.True(debugger.CanResume);
        Assert.Equal("Paused", debugger.Status);
        Assert.Contains("Pause requested 22", debugger.Notice);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WorkbenchCloseWaitsForThePrivateHandleAfterReviewOrContextReplacement(bool reviewDirty)
    {
        const string text = "# clean script";
        using var files = new ScriptFile(text);
        var fake = new ControlledLauncher { HoldDisposal = true };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOwnedScriptDebugLauncher>(fake));
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, TestContext.Current.CancellationToken);
        var debugger = shell.ViewModel.PrepareOwnedScriptDebugger()!;
        debugger.Launch();
        await fake.Launched.Task.WaitAsync(TestContext.Current.CancellationToken);
        fake.SendStop(11, files.Path);
        await UiTestHost.WaitForAsync(() => debugger.CanResume);

        try
        {
            if (reviewDirty)
            {
                var document = shell.ViewModel.SelectedDocument!;
                document.Text += "\n# Unsaved";
                shell.Window.Close();
                await UiTestHost.WaitForAsync(() => shell.Window.OwnedWindows.OfType<DocumentConfirmationWindow>().Any());
                var confirm = Assert.Single(shell.Window.OwnedWindows.OfType<DocumentConfirmationWindow>());
                await UiTestHost.WaitForAsync(() => Button(confirm, "CancelChangesButton").Bounds.Width > 0);
                Click(confirm, Button(confirm, "CancelChangesButton"));
                await UiTestHost.WaitForAsync(() => !confirm.IsVisible);
                Assert.True(shell.Window.IsVisible);
                Assert.False(fake.OwnerToken.IsCancellationRequested);
                Assert.True(debugger.CanResume);
                document.LoadPersistedText(text, files.Path);
            }
            else
            {
                shell.Window.DataContext = null;
            }

            shell.Window.Close();
            await fake.DisposeStarted.Task.WaitAsync(TestContext.Current.CancellationToken);
            Assert.True(shell.Window.IsVisible);
            Assert.False(debugger.CanResume || debugger.CanDetach);
        }
        finally
        {
            fake.FinishDisposal.TrySetResult();
        }

        await UiTestHost.WaitForAsync(() => !shell.Window.IsVisible);
        Assert.True(fake.IsDisposed);
    }

    private static void Open(MainWindow window, string name) =>
        window.FindControl<MenuItem>(name)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static Button Button(Window window, string name) => window.FindControl<Button>(name)!;

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }

    private static void Click(Window window, Control button, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left, modifiers);
        window.MouseUp(point, MouseButton.Left, modifiers);
    }

    private sealed class ScriptFile : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("psa-owned-debug");
        public string Path { get; }
        public string ReleasePath => System.IO.Path.Combine(_root.FullName, "release.txt");

        public ScriptFile(string text)
        {
            Path = System.IO.Path.Combine(_root.FullName, "Station calibration.ps1");
            File.WriteAllText(Path, text);
        }

        public void Dispose() => _root.Delete(recursive: true);
    }

    private sealed class ControlledLauncher : IOwnedScriptDebugLauncher, IOwnedScriptDebugInvocation
    {
        private readonly Channel<SessionEvent> _events = Channel.CreateUnbounded<SessionEvent>();
        public TaskCompletionSource Launched { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<long?> DetachId { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> DetachOutcome { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource PauseRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> PauseOutcome { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<long> ResumeId { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ResumeOutcome { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource DisposeStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FinishDisposal { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ChannelReader<SessionEvent> Events => _events.Reader;
        public int DetachCalls { get; private set; }
        public bool IsDisposed { get; private set; }
        public CancellationToken OwnerToken { get; private set; }
        public bool HoldDisposal { get; init; }
        public Guid LastExplicitWatchEvaluationId { get; private set; }
        public Func<long, int, string, DebuggerWatchEvaluationMode, CancellationToken, Task<OwnedDebuggerWatchValue?>>? ReadWatch { get; init; }
        public Func<long, Guid, Task<bool>>? InterruptWatch { get; init; }
        public Func<long, int, string, int, CancellationToken, Task<IReadOnlyList<CompletionItem>>>? CompleteImmediate { get; init; }
        public Func<long, int, string, int, CancellationToken, Task<CommandSignatureHelp?>>? ImmediateSignature { get; init; }
        public Func<long, int, CancellationToken, Task<OwnedDebuggerSourceCapture?>>? CapturedSource { get; init; }

        public Task<IOwnedScriptDebugInvocation> LaunchAsync(string path, string source, IReadOnlyList<OwnedScriptBreakpoint> breakpoints,
            CancellationToken ownerCancellation)
        {
            OwnerToken = ownerCancellation;
            Launched.SetResult();
            return Task.FromResult<IOwnedScriptDebugInvocation>(this);
        }

        public Task<bool> TryResumeAsync(long stopId, DebugResumeActionKind action)
        {
            ResumeId.TrySetResult(stopId);
            return ResumeOutcome.Task;
        }

        public Task<bool> TryDetachAsync(long? stopId)
        {
            DetachCalls++;
            DetachId.TrySetResult(stopId);
            return DetachOutcome.Task;
        }

        public Task<bool> TryPauseAsync()
        {
            PauseRequested.TrySetResult();
            return PauseOutcome.Task;
        }

        public Task<OwnedDebuggerWatchValue?> TryReadWatchAsync(long stopId, int frameIndex, string expression,
            DebuggerWatchEvaluationMode mode, CancellationToken cancellationToken, Guid evaluationId = default)
        {
            if (mode == DebuggerWatchEvaluationMode.Explicit)
            {
                LastExplicitWatchEvaluationId = evaluationId;
            }
            return ReadWatch?.Invoke(stopId, frameIndex, expression, mode, cancellationToken) ?? Task.FromResult<OwnedDebuggerWatchValue?>(null);
        }

        public Task<bool> TryInterruptWatchAsync(long stopId, Guid evaluationId) =>
            InterruptWatch?.Invoke(stopId, evaluationId) ?? Task.FromResult(false);

        public Task<IReadOnlyList<CompletionItem>> CompleteConsoleAsync(long stopId, int frameIndex, string draft, int caret,
            CancellationToken cancellationToken) =>
            CompleteImmediate?.Invoke(stopId, frameIndex, draft, caret, cancellationToken) ??
            Task.FromResult<IReadOnlyList<CompletionItem>>([]);

        public Task<CommandSignatureHelp?> GetConsoleSignatureAsync(long stopId, int frameIndex, string draft, int caret,
            CancellationToken cancellationToken) => ImmediateSignature?.Invoke(stopId, frameIndex, draft, caret, cancellationToken) ??
            Task.FromResult<CommandSignatureHelp?>(null);

        public Task<OwnedDebuggerSourceCapture?> ReadCapturedSourceAsync(long stopId, int frameIndex, CancellationToken cancellationToken) =>
            CapturedSource?.Invoke(stopId, frameIndex, cancellationToken) ?? Task.FromResult<OwnedDebuggerSourceCapture?>(null);

        public void SendStop(long id, string path) =>
            SendStop(new DebugStopInfo(path, 1, 1, "Script", "Script", 0, [], [], []) { StopId = id });

        public void SendStop(DebugStopInfo stop) => _events.Writer.TryWrite(new DebuggerStoppedEvent(stop, DateTimeOffset.UtcNow));

        public void SendResume(DebugResumeActionKind action) =>
            _events.Writer.TryWrite(new DebuggerResumedEvent(action, DateTimeOffset.UtcNow));

        public async ValueTask DisposeAsync()
        {
            DisposeStarted.TrySetResult();
            if (HoldDisposal)
            {
                await FinishDisposal.Task.ConfigureAwait(false);
            }
            IsDisposed = true;
            _events.Writer.TryComplete();
        }
    }
}
