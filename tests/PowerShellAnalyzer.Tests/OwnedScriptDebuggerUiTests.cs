using System.Threading.Channels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class OwnedScriptDebuggerUiTests
{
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
        Press(Key.Enter, PhysicalKey.Enter);
        Assert.True(debugger.IsReviewingConditions);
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
            (_, cancellationToken) => capture.Task.WaitAsync(cancellationToken))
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

    private static (OwnedScriptDebuggerWindow Window, OwnedScriptDebuggerViewModel Debugger) OpenOwned(MainWindow window)
    {
        Open(window, "StartOwnedScriptDebuggerMenuItem");
        var owned = Assert.Single(window.OwnedWindows.OfType<OwnedScriptDebuggerWindow>());
        return (owned, Assert.IsType<OwnedScriptDebuggerViewModel>(owned.DataContext));
    }

    [AvaloniaFact]
    public async Task KeyboardCallerInspectionUsesCapturedLocalsWithoutChangingTheOwnedExecutionFrame()
    {
        using var files = new ScriptFile("""
            function Invoke-PsaOwnedLeaf {
                $label = 'leaf-scope'
                Write-Output 'leaf-statement'
                Write-Output 'leaf-next'
            }
            function Invoke-PsaOwnedCaller {
                $label = 'caller-scope'
                Invoke-PsaOwnedLeaf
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
        var source = window.FindControl<TextBox>("OwnedDebugSource")!;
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
        DataGridRow? activeRow = null;
        await UiTestHost.WaitForAsync(() => (activeRow = stack.GetVisualDescendants().OfType<DataGridRow>()
            .SingleOrDefault(row => ReferenceEquals(row.DataContext, active) && row.Bounds.Height > 0)) is not null);
        Click(window, activeRow!);
        Assert.Same(active, stack.SelectedItem);
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(stack.SelectedItem, caller));
        Assert.True(stack.IsKeyboardFocusWithin);
        Assert.Contains("caller-scope", ReadLabel());
        Assert.Contains("|    8  ", source.Text);
        Assert.Equal($"Execution: {location}", execution.Text);
        Assert.Equal($"Caller: {Path.GetFileName(files.Path)}:8", inspection.Text);
        Assert.True(inspection.IsEffectivelyVisible);
        Assert.Equal(stopped, debugger.StopId);
        Assert.Equal(location, debugger.Location);
        Assert.DoesNotContain("leaf-statement", debugger.Output);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-inspected-caller-minimum.png", shell.ContentRoot)));

        var callerRow = Assert.Single(stack.GetVisualDescendants().OfType<DataGridRow>(),
            row => ReferenceEquals(row.DataContext, caller) && row.Bounds.Height > 0);
        var modifier = window.GetPlatformSettings()!.HotkeyConfiguration.CommandModifiers == KeyModifiers.Meta
            ? RawInputModifiers.Meta : RawInputModifiers.Control;
        Click(window, callerRow, modifier);
        await UiTestHost.WaitForAsync(() => stack.SelectedItem is null && debugger.SelectedFrame is null);
        Assert.Contains("leaf-scope", ReadLabel());
        Assert.False(inspection.IsEffectivelyVisible);
        Assert.True(stack.IsKeyboardFocusWithin);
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
        var caller = new DebugCallStackFrameInfo(1, "Caller", files.Path, 2, 1, "",
            hasStoredValues ? [new DebugVariableInfo("label", "String", "stored in caller", "stored in caller")] : []);
        launcher.SendStop(new DebugStopInfo(files.Path, 1, 1, "Leaf", "Leaf", 0, [], [active, caller], [activeLocal])
            { StopId = 42 });
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.Locals.Count == 1);
        var stack = window.FindControl<DataGrid>("OwnedDebugFrames")!;
        var availability = window.FindControl<TextBlock>("OwnedDebugLocalsAvailability")!;
        var source = window.FindControl<TextBox>("OwnedDebugSource")!;
        var callerFrame = Assert.Single(debugger.Frames, frame => frame.Name == "Caller");
        stack.SelectedItem = callerFrame;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(debugger.SelectedFrame, callerFrame) && availability.IsEffectivelyVisible);
        Assert.Equal(hasStoredValues ? "Stored values from this frame." : "No captured locals for this frame.", availability.Text);
        Assert.Equal("No captured source for this frame.", source.Text);
        if (hasStoredValues)
        {
            Assert.Equal("stored in caller", Assert.Single(debugger.Locals).Value);
        }
        else
        {
            Assert.Empty(debugger.Locals);
        }

        launcher.SendResume(DebugResumeActionKind.Continue);
        await UiTestHost.WaitForAsync(() => debugger.StopId is null && debugger.Status == "Running");
        Assert.Null(debugger.SelectedFrame);
        Assert.Empty(debugger.Frames);
        Assert.Empty(debugger.Locals);
        Assert.Equal(string.Empty, source.Text);
        Assert.False(availability.IsEffectivelyVisible);
        debugger.SelectedFrame = callerFrame;
        Assert.Null(debugger.SelectedFrame);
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
        var source = window.FindControl<TextBox>("OwnedDebugSource")!;
        var output = window.FindControl<TextBox>("OwnedDebugOutput")!;
        var stack = window.FindControl<DataGrid>("OwnedDebugFrames")!;
        var locals = window.FindControl<DataGrid>("OwnedDebugLocals")!;
        Assert.Equal(files.Path, debugger.SourcePath);
        Assert.Equal("Ready to start", status.Text);
        Assert.False(Button(window, "OwnedDebugDetach").IsEnabled);

        Click(window, Button(window, "OwnedDebugLaunch"));
        await UiTestHost.WaitForAsync(() => status.Text == "Paused" && debugger.StopId is > 0);
        var entry = debugger.StopId;
        Assert.Contains(">    1", source.Text);
        Assert.StartsWith($"{Path.GetFileName(files.Path)}:1:", debugger.Location);

        Click(window, Button(window, "OwnedDebugStepOver"));
        await UiTestHost.WaitForAsync(() => debugger.StopId is > 0 && debugger.StopId != entry &&
            debugger.Locals.Any(local => local.Name == "station" && local.Value.Contains("North Array", StringComparison.Ordinal)));
        var paused = debugger.StopId;
        Assert.Contains(">    2", source.Text);
        await UiTestHost.WaitForAsync(() => stack.GetVisualDescendants().OfType<DataGridRow>().Any(row => row.Bounds.Height > 0) &&
            locals.GetVisualDescendants().OfType<DataGridRow>().Any(row => row.Bounds.Height > 0));
        if (!detachWhileRunning)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-owned-script-paused-minimum.png", shell.ContentRoot)));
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
