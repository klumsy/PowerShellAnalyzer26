using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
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
