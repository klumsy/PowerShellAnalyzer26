using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed partial class OwnedScriptDebuggerUiTests
{
    [AvaloniaFact]
    public async Task CancelEvalButtonInterruptsRealPowerShellAndLeavesContinueOnTheSameStop()
    {
        using var files = new ScriptFile("'script output after Cancel Eval'\n");
        var witness = Path.Combine(Path.GetDirectoryName(files.Path)!, "watch-started");
        var literal = witness.Replace("'", "''", StringComparison.Ordinal);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var token = TestContext.Current.CancellationToken;
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        debugger.WatchExpression = $"$([System.IO.File]::WriteAllText('{literal}', 'running'); Microsoft.PowerShell.Utility\\Start-Sleep -Seconds 15; 48)";
        debugger.AddWatch();
        var row = Assert.Single(debugger.Watches);
        var launch = Button(window, "OwnedDebugLaunch");
        await UiTestHost.WaitForAsync(() => launch.Bounds.Width > 0);
        Click(window, launch);
        await UiTestHost.WaitForAsync(() => debugger.CanResume && row.State == "Manual only");
        var stop = debugger.StopId;
        Click(window, Button(window, "OwnedDebugWatchTab"));
        var eval = Button(window, "OwnedDebugEvaluateWatch");
        await UiTestHost.WaitForAsync(() => eval.IsEffectivelyEnabled && eval.Bounds.Width > 0);
        Click(window, eval);
        await UiTestHost.WaitForAsync(() => Equals(eval.Content, "Cancel Eval") && File.Exists(witness));
        Assert.True(eval.IsEffectivelyEnabled);
        Assert.False(Button(window, "OwnedDebugContinue").IsEffectivelyEnabled);
        Click(window, eval);
        await UiTestHost.WaitForAsync(() => debugger.CanResume && row.State == "Canceled", timeoutMs: 4000);
        Assert.Equal(stop, debugger.StopId);
        Assert.Equal("Evaluation canceled.", row.Value);
        Assert.Equal("Eval", eval.Content);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-watch-canceled-640.png", shell.ContentRoot)));
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed");
        Assert.Contains("script output after Cancel Eval", debugger.Output);
    }

    [AvaloniaFact]
    public async Task CancelEvalShowsPendingWithoutAdmittingStepAndPreservesPinnedCaptureAtMinimumSize()
    {
        using var files = new ScriptFile("'target'\n");
        var evaluation = new TaskCompletionSource<OwnedDebuggerWatchValue?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        (long Stop, Guid Id)? requested = null;
        var launcher = new ControlledLauncher
        {
            ReadWatch = (_, _, _, mode, _) => mode == DebuggerWatchEvaluationMode.Explicit ? evaluation.Task :
                Task.FromResult<OwnedDebuggerWatchValue?>(new("12", OwnedDebuggerWatchValueKind.Value)),
            InterruptWatch = (stop, id) =>
            {
                requested = (stop, id);
                return cancellation.Task;
            }
        };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOwnedScriptDebugLauncher>(launcher));
        var token = TestContext.Current.CancellationToken;
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        debugger.WatchExpression = "$reading";
        debugger.AddWatch();
        debugger.ToggleWatchPin();
        var row = Assert.Single(debugger.Watches);
        debugger.Launch();
        await launcher.Launched.Task.WaitAsync(token);
        var active = new DebugCallStackFrameInfo(0, "Active", files.Path, 1, 1, "", []) { HasVerifiedLocalScope = true };
        launcher.SendStop(new(files.Path, 1, 1, "Active", "Active", 0, [], [active], []) { StopId = 53 });
        await UiTestHost.WaitForAsync(() => debugger.CanResume && row.State == "Stored" && Button(window, "OwnedDebugWatchTab").Bounds.Width > 0);
        Click(window, Button(window, "OwnedDebugWatchTab"));
        var eval = Button(window, "OwnedDebugEvaluateWatch");
        await UiTestHost.WaitForAsync(() => eval.IsEffectivelyEnabled && eval.Bounds.Width > 0);
        Click(window, eval);
        await UiTestHost.WaitForAsync(() => Equals(eval.Content, "Cancel Eval"));
        Click(window, eval);
        await UiTestHost.WaitForAsync(() => !eval.IsEffectivelyEnabled && requested is not null);
        Assert.NotEqual(Guid.Empty, launcher.LastExplicitWatchEvaluationId);
        Assert.Equal((53L, launcher.LastExplicitWatchEvaluationId), requested);
        cancellation.SetResult(true);
        await UiTestHost.WaitForAsync(() => debugger.WatchAvailability.StartsWith("Cancellation requested", StringComparison.Ordinal));
        PressWatchKey(window, Key.F10, PhysicalKey.F10);
        Assert.False(launcher.ResumeId.Task.IsCompleted);
        Assert.False(debugger.CanResume);
        Assert.Equal(53, debugger.StopId);
        var expression = window.FindControl<TextBox>("OwnedDebugWatchExpression")!;
        Assert.True(expression.Bounds.Width >= 60);
        Assert.True(expression.TranslatePoint(new Point(expression.Bounds.Width, 0), window)!.Value.X <= eval.TranslatePoint(default, window)!.Value.X);
        Assert.Equal(new Size(640, 480), window.ClientSize);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-watch-cancel-pending-640.png", shell.ContentRoot)));
        evaluation.SetResult(new("Evaluation canceled.", OwnedDebuggerWatchValueKind.Canceled));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && row.State == "Canceled");
        Assert.Equal(53, debugger.StopId);
        Assert.Equal("12", row.Value);
        Assert.Contains("Evaluation canceled.", row.Details);
        Assert.True(eval.IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public async Task OwnedWatchCanFreezeAnUnpinnedValueAcrossRealStepsAndEnableWithoutReading()
    {
        using var files = new ScriptFile("$reading = 12\n$reading = 24\n$reading = 36\n$reading\n");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var token = TestContext.Current.CancellationToken;
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        debugger.WatchExpression = "$reading";
        debugger.AddWatch();
        var row = Assert.Single(debugger.Watches);
        var launch = Button(window, "OwnedDebugLaunch");
        await UiTestHost.WaitForAsync(() => launch.Bounds.Width > 0);
        Click(window, launch);
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        var entry = debugger.StopId;
        Click(window, Button(window, "OwnedDebugStepOver"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != entry && row.Value == "12");
        var frozenStop = debugger.StopId;
        Click(window, Button(window, "OwnedDebugWatchTab"));
        await UseWatchStateAction(window, "Disable Watch");
        var eval = Button(window, "OwnedDebugEvaluateWatch");
        Assert.False(row.IsEnabled);
        Assert.False(row.IsPinned);
        Assert.Equal("Disabled", row.State);
        Assert.False(eval.IsEffectivelyEnabled);

        Click(window, Button(window, "OwnedDebugStepOver"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != frozenStop &&
            debugger.VisibleLocals.Any(local => local is { Name: "reading", Value: "24" }));
        var secondStop = debugger.StopId;
        Assert.Equal("12", row.Value);
        Assert.Contains($"stop {frozenStop}", row.Details);
        Assert.Equal("Frozen Watch Value", debugger.CaptureSelectedWatchValue()?.Caption);
        Assert.Equal(new Size(640, 480), window.ClientSize);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-watch-disabled-640.png", shell.ContentRoot)));

        await UseWatchStateAction(window, "Enable Watch");
        Assert.True(row.IsEnabled);
        Assert.Equal("Deferred", row.State);
        Assert.True(eval.IsEffectivelyEnabled);
        Assert.Equal(secondStop, debugger.StopId);
        Click(window, Button(window, "OwnedDebugStepOver"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != secondStop && row.Value == "36");
        Assert.Equal("Stored", row.State);
        Assert.Same(row, debugger.SelectedWatch);
    }

    [AvaloniaFact]
    public async Task DisablingOwnedWatchCancelsPendingReadAndRetiresItsReplyAcrossEnableAndEdit()
    {
        using var files = new ScriptFile("'target'\n");
        var late = new TaskCompletionSource<OwnedDebuggerWatchValue?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = new List<(int Frame, string Expression, DebuggerWatchEvaluationMode Mode, CancellationToken Token)>();
        var launcher = new ControlledLauncher
        {
            ReadWatch = (_, frame, expression, mode, token) =>
            {
                requests.Add((frame, expression, mode, token));
                return frame == 1 ? late.Task : Task.FromResult<OwnedDebuggerWatchValue?>(new("original", OwnedDebuggerWatchValueKind.Value));
            }
        };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOwnedScriptDebugLauncher>(launcher));
        var token = TestContext.Current.CancellationToken;
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        debugger.WatchExpression = "$reading";
        debugger.AddWatch();
        debugger.ToggleWatchPin();
        var row = Assert.Single(debugger.Watches);
        debugger.Launch();
        await launcher.Launched.Task.WaitAsync(token);
        var active = new DebugCallStackFrameInfo(0, "Active", files.Path, 1, 1, "", []) { HasVerifiedLocalScope = true };
        var caller = new DebugCallStackFrameInfo(1, "Caller", files.Path, 2, 1, "", []) { HasVerifiedLocalScope = true };
        launcher.SendStop(new(files.Path, 1, 1, "Active", "Active", 0, [], [active, caller], []) { StopId = 31 });
        await UiTestHost.WaitForAsync(() => debugger.CanResume && row.State == "Stored" && Button(window, "OwnedDebugWatchTab").Bounds.Width > 0);
        Click(window, Button(window, "OwnedDebugWatchTab"));
        var stack = window.FindControl<DataGrid>("OwnedDebugFrames")!;
        stack.SelectedItem = Assert.Single(debugger.Frames, frame => frame.Index == 1);
        await UiTestHost.WaitForAsync(() => requests.Count == 2);
        var pending = requests[1];
        Assert.False(pending.Token.IsCancellationRequested);
        await UseWatchStateAction(window, "Disable Watch");
        Assert.True(pending.Token.IsCancellationRequested);
        Assert.False(debugger.CanEvaluateWatch);
        await debugger.EvaluateWatchAsync();
        stack.SelectedItem = Assert.Single(debugger.Frames, frame => frame.Index == 0);
        Assert.Equal(2, requests.Count);
        Assert.Equal("original", row.Value);
        Assert.Contains("frame #0", row.Details);

        await UseWatchStateAction(window, "Enable Watch");
        late.SetResult(new("obsolete value", OwnedDebuggerWatchValueKind.Value));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Equal("original", row.Value);
        Assert.True(debugger.CanEvaluateWatch);
        Assert.Equal(2, requests.Count);
        await UseWatchStateAction(window, "Disable Watch");
        Assert.True(debugger.BeginWatchEdit());
        debugger.WatchExpression = "$newReading";
        debugger.SubmitWatchInput();
        Assert.True(row.IsPinned);
        Assert.False(row.IsEnabled);
        Assert.Equal("$newReading", row.Expression);
        Assert.Equal("Disabled", row.State);
        Assert.Empty(row.Value);
        Assert.Equal(2, requests.Count);
    }

    private static async Task UseWatchStateAction(Window window, string label)
    {
        var grid = window.FindControl<DataGrid>("OwnedDebugWatches")!;
        await UiTestHost.WaitForAsync(() => grid.IsEffectivelyVisible && grid.Bounds.Width > 0 && grid.ContextMenu is null &&
            grid.GetVisualDescendants().OfType<DataGridRow>().Any(row => ReferenceEquals(row.DataContext, grid.SelectedItem)));
        Assert.True(grid.Focus());
        PressWatchKey(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        MenuItem? action = null;
        await UiTestHost.WaitForAsync(() => grid.ContextMenu is { IsOpen: true } menu && (action = menu.Items.OfType<MenuItem>()
            .SingleOrDefault(item => Equals(item.Header, label) && item.Bounds.Width > 0)) is not null);
        var entry = Assert.IsType<MenuItem>(action);
        var popup = TopLevel.GetTopLevel(entry)!;
        var point = entry.TranslatePoint(new Point(entry.Bounds.Width / 2, entry.Bounds.Height / 2), popup)!.Value;
        popup.MouseDown(point, MouseButton.Left);
        popup.MouseUp(point, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => grid.ContextMenu is null);
    }

    [AvaloniaFact]
    public async Task OwnedWatchEditPreservesDraftAndPinButRejectsTheOldCaptureAndLateRead()
    {
        using var files = new ScriptFile("'target'\n");
        var late = new TaskCompletionSource<OwnedDebuggerWatchValue?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = new List<(int Frame, string Expression, DebuggerWatchEvaluationMode Mode)>();
        var launcher = new ControlledLauncher
        {
            ReadWatch = (_, frame, expression, mode, _) =>
            {
                requests.Add((frame, expression, mode));
                return (frame, expression, mode) switch
                {
                    (1, "$reading", _) => late.Task,
                    (_, "$reading * 2", DebuggerWatchEvaluationMode.Automatic) =>
                        Task.FromResult<OwnedDebuggerWatchValue?>(new("Requires Eval", OwnedDebuggerWatchValueKind.ManualOnly)),
                    _ => Task.FromResult<OwnedDebuggerWatchValue?>(new(mode == DebuggerWatchEvaluationMode.Explicit ? "24" : "12",
                        OwnedDebuggerWatchValueKind.Value))
                };
            }
        };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOwnedScriptDebugLauncher>(launcher));
        var token = TestContext.Current.CancellationToken;
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        debugger.WatchExpression = "$other";
        debugger.AddWatch();
        debugger.WatchExpression = "$reading";
        debugger.AddWatch();
        debugger.ToggleWatchPin();
        var row = debugger.SelectedWatch!;
        debugger.WatchExpression = "$unsent";
        debugger.Launch();
        await launcher.Launched.Task.WaitAsync(token);
        var active = new DebugCallStackFrameInfo(0, "Active", files.Path, 1, 1, "", []) { HasVerifiedLocalScope = true };
        var caller = new DebugCallStackFrameInfo(1, "Caller", files.Path, 2, 1, "", []) { HasVerifiedLocalScope = true };
        launcher.SendStop(new(files.Path, 1, 1, "Active", "Active", 0, [], [active, caller], []) { StopId = 31 });
        await UiTestHost.WaitForAsync(() => debugger.CanResume && row.State == "Stored");
        await UiTestHost.WaitForAsync(() => Button(window, "OwnedDebugWatchTab").Bounds.Width > 0);
        Click(window, Button(window, "OwnedDebugWatchTab"));
        var grid = window.FindControl<DataGrid>("OwnedDebugWatches")!;
        var field = window.FindControl<TextBox>("OwnedDebugWatchExpression")!;
        var stack = window.FindControl<DataGrid>("OwnedDebugFrames")!;
        stack.SelectedItem = Assert.Single(debugger.Frames, frame => frame.Index == 1);
        await UiTestHost.WaitForAsync(() => row.State == "Last value" && grid.IsEffectivelyVisible && grid.Bounds.Width > 0);
        Assert.Equal("12", row.Value);
        Assert.True(grid.Focus());
        PressWatchKey(window, Key.F2, PhysicalKey.F2);
        Assert.True(debugger.IsEditingWatch);
        Assert.True(field.IsFocused);
        Assert.Equal("$reading", field.SelectedText);
        window.KeyTextInput("$other");
        PressWatchKey(window, Key.Enter, PhysicalKey.Enter);
        Assert.True(debugger.IsEditingWatch);
        Assert.Contains("already", debugger.WatchAvailability);
        PressWatchKey(window, Key.Escape, PhysicalKey.Escape);
        Assert.True(grid.IsKeyboardFocusWithin);
        Assert.Equal("$unsent", field.Text);
        Assert.Equal("$reading", row.Expression);

        PressWatchKey(window, Key.F2, PhysicalKey.F2);
        window.KeyTextInput("$reading * 2");
        var apply = Button(window, "OwnedDebugAddWatch");
        var cancel = Button(window, "OwnedDebugCancelWatchEdit");
        await UiTestHost.WaitForAsync(() => Equals(apply.Content, "Apply") && cancel.IsEffectivelyVisible && cancel.Bounds.Width > 0);
        Assert.Equal(new Size(640, 480), window.ClientSize);
        Assert.True(field.Bounds.Width >= 80);
        Assert.True(field.TranslatePoint(new Point(field.Bounds.Width, 0), window)!.Value.X <= apply.TranslatePoint(default, window)!.Value.X);
        Assert.False(Button(window, "OwnedDebugEvaluateWatch").IsEffectivelyVisible);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-watch-edit-640.png", shell.ContentRoot)));
        PressWatchKey(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => row.State == "Manual only");
        Assert.True(grid.IsKeyboardFocusWithin);
        Assert.Same(row, debugger.SelectedWatch);
        Assert.Same(row, grid.SelectedItem);
        Assert.True(row.IsPinned);
        Assert.Equal("$reading * 2", row.Expression);
        Assert.Equal("$unsent", field.Text);
        late.SetResult(new("obsolete value", OwnedDebuggerWatchValueKind.Value));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Equal("Requires Eval", row.Value);
        Assert.DoesNotContain("stop 31", row.Details);
        Assert.All(requests, request => Assert.Equal(DebuggerWatchEvaluationMode.Automatic, request.Mode));
        Click(window, Button(window, "OwnedDebugEvaluateWatch"));
        await UiTestHost.WaitForAsync(() => row.Value == "24");
        Assert.Equal((1, "$reading * 2", DebuggerWatchEvaluationMode.Explicit), requests[^1]);
        Assert.Equal(31, debugger.StopId);
    }

    [AvaloniaFact]
    public async Task OwnedLocalMenuPinsTheExactCaptureWithoutEvaluatingOrUsingARetiredFrame()
    {
        using var files = new ScriptFile("'target'\n");
        var watchReads = 0;
        var launcher = new ControlledLauncher
        {
            ReadWatch = (_, _, _, _, _) =>
            {
                watchReads++;
                return Task.FromResult<OwnedDebuggerWatchValue?>(null);
            }
        };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOwnedScriptDebugLauncher>(launcher));
        var token = TestContext.Current.CancellationToken;
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var workspace = Assert.Single(shell.ViewModel.Runspaces);
        var (window, debugger) = OpenOwned(shell.Window);
        debugger.WatchExpression = "$unsent";
        debugger.Launch();
        await launcher.Launched.Task.WaitAsync(token);
        var active = new DebugCallStackFrameInfo(0, "Active", files.Path, 1, 1, "", [new("reading", "String", "active value", "active raw")])
            { HasVerifiedLocalScope = true };
        var caller = new DebugCallStackFrameInfo(1, "Caller", files.Path, 2, 1, "", [new("sample reading", "String", "caller capture", "caller raw")]);
        launcher.SendStop(new(files.Path, 1, 1, "Active", "Active", 0, [], [active, caller], active.Locals) { StopId = 42 });
        var grid = window.FindControl<DataGrid>("OwnedDebugLocals")!;
        await UiTestHost.WaitForAsync(() => debugger.CanResume && FindRow("reading") is not null);
        var row = FindRow("reading")!;
        var point = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Right);
        window.MouseUp(point, MouseButton.Right);
        var oldAction = await PinAction();
        Assert.Equal("reading", debugger.SelectedLocal?.Name);
        window.FindControl<DataGrid>("OwnedDebugFrames")!.SelectedItem = Assert.Single(debugger.Frames, frame => frame.Index == 1);
        await UiTestHost.WaitForAsync(() => FindRow("sample reading") is not null);
        oldAction.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Empty(debugger.Watches);
        grid.ContextMenu?.Close();

        Click(window, FindRow("sample reading")!);
        PressWatchKey(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        var action = await PinAction();
        var popup = TopLevel.GetTopLevel(action)!;
        var pinPoint = action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), popup)!.Value;
        popup.MouseDown(pinPoint, MouseButton.Left);
        popup.MouseUp(pinPoint, MouseButton.Left);
        var watches = window.FindControl<DataGrid>("OwnedDebugWatches")!;
        await UiTestHost.WaitForAsync(() => debugger.IsWatchPaneOpen && watches.IsKeyboardFocusWithin);
        var watch = Assert.Single(debugger.Watches);
        Assert.Equal("${sample reading}", watch.Expression);
        Assert.Equal("caller capture", watch.Value);
        Assert.Contains("frame #1", watch.Details);
        Assert.Equal("Captured", watch.State);
        Assert.True(watch.IsPinned);
        Assert.False(debugger.CanEvaluateWatch);
        Assert.Equal(0, watchReads);
        Assert.Same(watch, watches.SelectedItem);
        Assert.Equal("$unsent", debugger.WatchExpression);
        Assert.Empty(workspace.WatchEntries);

        DataGridRow? FindRow(string name) => grid.GetVisualDescendants().OfType<DataGridRow>()
            .FirstOrDefault(row => row.DataContext is OwnedScriptDebuggerViewModel.Local local && local.Name == name && row.Bounds.Height > 0);

        async Task<MenuItem> PinAction()
        {
            await UiTestHost.WaitForAsync(() => grid.ContextMenu is { IsOpen: true } menu && menu.Items[1] is MenuItem { Bounds.Width: > 0 });
            Assert.Equal("Add to Watch", Assert.IsType<MenuItem>(grid.ContextMenu!.Items[0]).Header);
            var pin = Assert.IsType<MenuItem>(grid.ContextMenu.Items[1]);
            Assert.Equal("Pin in Watch", pin.Header);
            return pin;
        }
    }

    private static void PressWatchKey(TopLevel window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }

    [AvaloniaFact]
    public async Task OwnedLocalWatchMenuReusesAndPinsALiveWatchWithoutChangingTheStop()
    {
        const string source = "$reading = 12\n$reading = 24\n$reading = 36\n$reading\n";
        using var files = new ScriptFile(source);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var token = TestContext.Current.CancellationToken;
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var launch = Button(window, "OwnedDebugLaunch");
        await UiTestHost.WaitForAsync(() => launch.Bounds.Width > 0);
        Click(window, launch);
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId is not null);
        var entry = debugger.StopId;
        Click(window, Button(window, "OwnedDebugStepOver"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != entry &&
            debugger.VisibleLocals.Any(local => local is { Name: "reading", Value: "12" }));
        var stop = debugger.StopId;
        await UseLocalAction("Add to Watch");
        var watch = Assert.Single(debugger.Watches);
        Assert.False(watch.IsPinned);
        Assert.Equal("$reading", watch.Expression);
        Assert.Equal("12", watch.Value);
        Assert.Equal("Captured", watch.State);
        Assert.Equal(stop, debugger.StopId);

        Click(window, Button(window, "OwnedDebugStepOver"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != stop && watch.Value == "24");
        stop = debugger.StopId;
        Click(window, Button(window, "OwnedDebugLocalsTab"));
        await UseLocalAction("Pin in Watch");
        Assert.Same(watch, Assert.Single(debugger.Watches));
        Assert.True(watch.IsPinned);
        Assert.Equal("24", watch.Value);
        Assert.Equal("Captured", watch.State);
        Assert.Equal(stop, debugger.StopId);
        Assert.Contains($"stop {stop}", watch.Details);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-watch-from-local-640.png", shell.ContentRoot)));
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed");
        Assert.Equal("Last value", watch.State);
        Assert.Equal("24", watch.Value);
        Assert.Equal(source, await File.ReadAllTextAsync(files.Path, token));

        async Task UseLocalAction(string label)
        {
            var grid = window.FindControl<DataGrid>("OwnedDebugLocals")!;
            DataGridRow? row = null;
            await UiTestHost.WaitForAsync(() => grid.IsEffectivelyVisible && (row = grid.GetVisualDescendants().OfType<DataGridRow>()
                .FirstOrDefault(item => item.DataContext is OwnedScriptDebuggerViewModel.Local { Name: "reading" } &&
                    item.Bounds.Height > 0)) is not null);
            var target = Assert.IsType<DataGridRow>(row);
            var point = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            MenuItem? action = null;
            await UiTestHost.WaitForAsync(() => grid.ContextMenu is { IsOpen: true } menu && (action = menu.Items.OfType<MenuItem>()
                .SingleOrDefault(item => Equals(item.Header, label) && item.Bounds.Width > 0)) is not null);
            var entry = Assert.IsType<MenuItem>(action);
            var popup = TopLevel.GetTopLevel(entry)!;
            var click = entry.TranslatePoint(new Point(entry.Bounds.Width / 2, entry.Bounds.Height / 2), popup)!.Value;
            popup.MouseDown(click, MouseButton.Left);
            popup.MouseUp(click, MouseButton.Left);
            var watches = window.FindControl<DataGrid>("OwnedDebugWatches")!;
            await UiTestHost.WaitForAsync(() => debugger.IsWatchPaneOpen && watches.IsKeyboardFocusWithin &&
                grid.ContextMenu is null);
        }
    }

    [AvaloniaFact]
    public async Task OwnedWatchesAddPassivelyEvaluateExplicitlyAndRetainPinnedCapturesAtMinimumSize()
    {
        const string source = "$samples = @{ Qty = 10 }\n$samples['Qty'] = 20\n$samples['Qty'] = 30\n$samples['Qty']\n";
        using var files = new ScriptFile(source);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var token = TestContext.Current.CancellationToken;
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var workspace = Assert.Single(shell.ViewModel.Runspaces);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var switcher = Button(window, "OwnedDebugWatchTab");
        await UiTestHost.WaitForAsync(() => switcher.IsEffectivelyVisible && switcher.Bounds.Width > 0);
        var expression = window.FindControl<TextBox>("OwnedDebugWatchExpression")!;
        var grid = window.FindControl<DataGrid>("OwnedDebugWatches")!;
        var pin = Button(window, "OwnedDebugPinWatch");
        var eval = Button(window, "OwnedDebugEvaluateWatch");
        Click(window, switcher);
        await UiTestHost.WaitForAsync(() => expression.IsEffectivelyVisible && expression.IsFocused);
        var stored = AddWatch("$samples['Qty']");
        var computed = AddWatch("$samples['Qty'] * 2");
        Assert.Same(computed, debugger.SelectedWatch);
        Assert.False(eval.IsEffectivelyEnabled);

        Click(window, Button(window, "OwnedDebugLaunch"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId is not null);
        var entry = debugger.StopId;
        Click(window, Button(window, "OwnedDebugStepOver"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != entry && stored.State == "Stored" &&
            computed.State == "Manual only");
        Assert.Equal("10", stored.Value);
        Assert.Same(computed, grid.SelectedItem);
        var stop = debugger.StopId;
        Assert.True(eval.IsEffectivelyEnabled);
        Click(window, eval);
        await UiTestHost.WaitForAsync(() => computed.State == "Evaluated" && debugger.CanResume);
        Assert.Equal("20", computed.Value);
        Assert.Equal(stop, debugger.StopId);
        Click(window, pin);
        Assert.True(computed.IsPinned);
        Assert.Equal("Unpin", pin.Content);
        AssertControlsFit();
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-watch-paused-640.png", shell.ContentRoot)));

        Click(window, Button(window, "OwnedDebugStepOver"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != stop && stored.Value == "20" && computed.State == "Last value");
        Assert.Equal("20", computed.Value);
        Assert.Equal("Stored", stored.State);
        var row = Assert.Single(grid.GetVisualDescendants().OfType<DataGridRow>(), item => ReferenceEquals(item.DataContext, computed));
        Click(window, row);
        Assert.True(grid.IsKeyboardFocusWithin);
        Press(Key.C, PhysicalKey.C, RawInputModifiers.Control);
        Assert.Equal("20", await window.Clipboard!.TryGetTextAsync());
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed" && stored.State == "No frame");
        Assert.Equal(string.Empty, stored.Value);
        Assert.Equal("Last value", computed.State);
        Assert.Equal("20", computed.Value);
        Assert.False(eval.IsEffectivelyEnabled);
        AssertControlsFit();
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-watch-retained-640.png", shell.ContentRoot)));
        Click(window, Button(window, "OwnedDebugRestart"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != stop && computed.State == "Last value");
        Assert.Equal("20", computed.Value);
        Assert.Contains($"stop {stop}", computed.Details);
        Assert.Same(computed, debugger.SelectedWatch);
        Click(window, row);
        Press(Key.Delete, PhysicalKey.Delete);
        Assert.Same(stored, Assert.Single(debugger.Watches));
        Assert.Empty(workspace.WatchEntries);
        Assert.Equal(source, await File.ReadAllTextAsync(files.Path, token));

        OwnedScriptDebuggerViewModel.WatchRow AddWatch(string text)
        {
            Assert.True(expression.Focus());
            window.KeyTextInput(text);
            Press(Key.Enter, PhysicalKey.Enter);
            return Assert.Single(debugger.Watches, row => row.Expression == text);
        }

        void AssertControlsFit()
        {
            Assert.Equal(new Size(640, 480), window.ClientSize);
            var controls = new Control[] { expression, Button(window, "OwnedDebugAddWatch"), eval, pin, Button(window, "OwnedDebugRemoveWatch") };
            var bounds = controls.Select(control => new Rect(control.TranslatePoint(default, window)!.Value, control.Bounds.Size)).ToArray();
            Assert.True(bounds[0].Width >= 80);
            Assert.All(bounds, rect => Assert.True(new Rect(window.ClientSize).Contains(rect)));
            for (var i = 1; i < bounds.Length; i++)
            {
                Assert.True(bounds[i - 1].Right <= bounds[i].Left);
            }
            Assert.True(grid.Bounds.Height >= 68);
        }

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }

    [AvaloniaFact]
    public async Task OwnedWatchIgnoresAFormerFrameReplyAndDoesNotTreatUnverifiedFramesAsExecutable()
    {
        using var files = new ScriptFile("'target'\n");
        var oldFrameRead = new TaskCompletionSource<OwnedDebuggerWatchValue?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requested = new List<(long Stop, int Frame, DebuggerWatchEvaluationMode Mode)>();
        var launcher = new ControlledLauncher
        {
            ReadWatch = (stop, frame, expression, mode, _) =>
            {
                Assert.Equal("$reading", expression);
                requested.Add((stop, frame, mode));
                return frame == 0 ? oldFrameRead.Task :
                    Task.FromResult<OwnedDebuggerWatchValue?>(new("caller value", OwnedDebuggerWatchValueKind.Value));
            }
        };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOwnedScriptDebugLauncher>(launcher));
        var token = TestContext.Current.CancellationToken;
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        debugger.WatchExpression = "$reading";
        debugger.AddWatch();
        debugger.ToggleWatchPin();
        var row = Assert.Single(debugger.Watches);
        debugger.Launch();
        await launcher.Launched.Task.WaitAsync(token);
        var active = new DebugCallStackFrameInfo(0, "Active", files.Path, 1, 1, "", []) { HasVerifiedLocalScope = true };
        var caller = new DebugCallStackFrameInfo(1, "Caller", files.Path, 2, 1, "", []) { HasVerifiedLocalScope = true };
        var unverified = new DebugCallStackFrameInfo(2, "Unverified", files.Path, 3, 1, "", []);
        launcher.SendStop(new DebugStopInfo(files.Path, 1, 1, "Active", "Active", 0, [], [active, caller, unverified], []) { StopId = 19 });
        await UiTestHost.WaitForAsync(() => requested.Count == 1);
        var stack = window.FindControl<DataGrid>("OwnedDebugFrames")!;
        stack.SelectedItem = Assert.Single(debugger.Frames, frame => frame.Index == 1);
        await UiTestHost.WaitForAsync(() => row.Value == "caller value");
        Assert.Contains("frame #1", row.Details);
        oldFrameRead.SetResult(new("must not appear", OwnedDebuggerWatchValueKind.Value));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Equal("caller value", row.Value);
        stack.SelectedItem = Assert.Single(debugger.Frames, frame => frame.Index == 2);
        await UiTestHost.WaitForAsync(() => row.State == "Last value");
        Assert.False(debugger.CanEvaluateWatch);
        Assert.Equal("caller value", row.Value);
        Assert.Equal(new[] { (19L, 0, DebuggerWatchEvaluationMode.Automatic), (19L, 1, DebuggerWatchEvaluationMode.Automatic) }, requested);
    }
}
