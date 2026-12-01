using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed partial class OwnedScriptDebuggerUiTests
{
    [AvaloniaFact]
    public async Task OwnedKeyboardStepsThroughNativeFramesAndDisplaysCapturedLocalChanges()
    {
        const string script = """
            function Get-StationReading {
                $reading = 23
                $reading = 28
                $reading
            }
            $station = 'North ridge'
            $result = Get-StationReading
            $verdict = $result + 1
            Write-Output "Result: $verdict"
            """;
        using var files = new ScriptFile(script);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var token = TestContext.Current.CancellationToken;
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var actions = window.FindControl<StackPanel>("OwnedDebugActionBar")!;
        var launch = Button(window, "OwnedDebugLaunch");
        await UiTestHost.WaitForAsync(() => launch.IsEffectivelyVisible && launch.Bounds.Width > 0);
        Assert.True(launch.Focus());
        AssertToolbarFits();
        PressWatchKey(window, Key.F5, PhysicalKey.F5);
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.Frames.Any(frame => frame.IsActive));
        for (var attempt = 0; Active().Line < 7 && attempt < 4; attempt++)
        {
            await StepAsync(Key.F10, PhysicalKey.F10);
        }
        Assert.Equal(7, Active().Line);

        await StepAsync(Key.F11, PhysicalKey.F11);
        Assert.Contains("Get-StationReading", Active().Name);
        // The native debugger may expose the function's opening sequence point before its first assignment.
        if (Active().Line == 1)
        {
            await StepAsync(Key.F10, PhysicalKey.F10);
        }
        Assert.Equal(2, Active().Line);
        Assert.DoesNotContain(debugger.Locals, local => local.Name == "reading");
        await StepAsync(Key.F10, PhysicalKey.F10);
        Assert.Equal(3, Active().Line);
        Assert.Equal("New", Assert.Single(debugger.Locals, local => local.Name == "reading").ChangeBadge);
        await StepAsync(Key.F10, PhysicalKey.F10);
        Assert.Equal(4, Active().Line);
        var reading = Assert.Single(debugger.Locals, local => local.Name == "reading");
        Assert.Equal(("28", "23", "Changed"), (reading.Value, reading.PreviousValue, reading.ChangeBadge));
        var filter = window.FindControl<TextBox>("OwnedDebugLocalsFilter")!;
        var locals = window.FindControl<DataGrid>("OwnedDebugLocals")!;
        filter.Text = "reading";
        DataGridRow? realized = null;
        await UiTestHost.WaitForAsync(() => (realized = locals.GetVisualDescendants().OfType<DataGridRow>()
            .FirstOrDefault(row => ReferenceEquals(row.DataContext, reading) && row.Bounds.Height > 0)) is not null);
        var localRow = realized!;
        var badge = Assert.Single(localRow.GetVisualDescendants().OfType<TextBlock>(), text =>
            text.Name == "OwnedDebugLocalChange" && text.IsEffectivelyVisible);
        Assert.Equal("Changed", badge.Text);
        AssertToolbarFits();
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-keyboard-step-640.png", shell.ContentRoot)));
        Click(window, localRow);
        PressWatchKey(window, Key.C, PhysicalKey.C, RawInputModifiers.Control);
        var copy = await window.Clipboard!.TryGetTextAsync();
        Assert.Contains("Value: 28", copy);
        Assert.Contains("Previous value (System.Int32): 23", copy);
        var paused = debugger.StopId;
        PressWatchKey(window, Key.Enter, PhysicalKey.Enter);
        var flyout = (Flyout)window.Resources["OwnedDebugLocalValueFlyout"]!;
        var content = Assert.IsType<StackPanel>(flyout.Content);
        TextBox? previousBox = null;
        await UiTestHost.WaitForAsync(() => flyout.IsOpen && (previousBox = content.GetVisualDescendants()
            .OfType<TextBox>().SingleOrDefault(box => box.Name == "OwnedDebugPreviousLocalValue")) is
            { IsEffectivelyVisible: true, Bounds.Width: > 0 });
        var previous = Assert.IsType<TextBox>(previousBox);
        Assert.Equal("23", previous.Text);
        Assert.True(previous.IsReadOnly);
        Assert.Equal(paused, debugger.StopId);
        var presenter = Assert.IsType<FlyoutPresenter>(previous.FindAncestorOfType<FlyoutPresenter>());
        Assert.True(new Rect(window.ClientSize).Inflate(0.25).Contains(
            new Rect(presenter.TranslatePoint(default, window)!.Value, presenter.Bounds.Size)));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-local-previous-value-640.png", shell.ContentRoot)));
        var popup = TopLevel.GetTopLevel(previous)!;
        popup.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && locals.IsKeyboardFocusWithin);

        var stack = window.FindControl<DataGrid>("OwnedDebugFrames")!;
        stack.SelectedItem = Assert.Single(debugger.Frames, frame => !frame.IsActive && frame.Line >= 7);
        await UiTestHost.WaitForAsync(() => debugger.IsInspectingCaller);
        Assert.Equal(paused, debugger.StopId);
        Assert.DoesNotContain(debugger.Locals, local => local.Name == "reading");
        await StepAsync(Key.F11, PhysicalKey.F11, RawInputModifiers.Shift);
        Assert.True(Active().Line >= 7);
        Assert.DoesNotContain("Get-StationReading", Active().Name);
        Assert.Same(Active(), debugger.SelectedFrame);
        PressWatchKey(window, Key.F5, PhysicalKey.F5);
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed" && debugger.Output.Contains("Result: 29"));
        Assert.Empty(debugger.Locals);
        Assert.DoesNotContain(Assert.Single(shell.ViewModel.Runspaces).TranscriptBlocks, block => block.HasCommandText);
        Assert.Equal(script, await File.ReadAllTextAsync(files.Path, token));

        OwnedScriptDebuggerViewModel.Frame Active() => Assert.Single(debugger.Frames, frame => frame.IsActive);

        async Task StepAsync(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            var stop = debugger.StopId;
            var output = window.FindControl<TextBox>("OwnedDebugOutput")!;
            Assert.True(output.Focus());
            PressWatchKey(window, key, physical, modifiers);
            await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != stop);
        }

        void AssertToolbarFits()
        {
            Assert.Equal(new Size(640, 480), window.ClientSize);
            var visible = actions.Children.OfType<Button>().Where(button => button.IsEffectivelyVisible).ToArray();
            Assert.Equal(8, visible.Length);
            var bounds = visible.Select(button => new Rect(button.TranslatePoint(default, window)!.Value, button.Bounds.Size)).ToArray();
            Assert.All(bounds, rect => Assert.True(new Rect(window.ClientSize).Contains(rect)));
            for (var i = 1; i < bounds.Length; i++)
            {
                Assert.Equal(bounds[0].Y, bounds[i].Y, precision: 1);
                Assert.True(bounds[i - 1].Right < bounds[i].Left);
            }
        }
    }

    [AvaloniaFact]
    public async Task OwnedLocalDeltaMarkersDoNotExposeUnverifiedFramesOrNonScalarSnapshots()
    {
        using var files = new ScriptFile("'fixture'\n");
        var launcher = new ControlledLauncher();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOwnedScriptDebugLauncher>(launcher));
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, TestContext.Current.CancellationToken);
        var (window, debugger) = OpenOwned(shell.Window);
        debugger.Launch();
        await launcher.Launched.Task.WaitAsync(TestContext.Current.CancellationToken);
        var untrusted = new DebugVariableChange("Fixture", "do not project");
        DebugVariableInfo[] captures =
        [
            new("counter", "System.Int32", "5", 5) { Change = new("System.Int32", "3") },
            new("items", "List", "[1, 2]", null) { IsSummary = true, Change = untrusted },
            new("deferred", "Fixture", "<Fixture>", null) { IsTypeOnly = true, Change = untrusted }
        ];
        var active = new DebugCallStackFrameInfo(0, "Active", files.Path, 1, 1, "", captures) { HasVerifiedLocalScope = true };
        var caller = new DebugCallStackFrameInfo(1, "Unverified", files.Path, 1, 1, "", captures);
        launcher.SendStop(new(files.Path, 1, 1, "Active", "Active", 0, [], [active, caller], captures) { StopId = 43 });
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.Locals.Count == 3);
        Assert.Equal("counter", Assert.Single(debugger.Locals, local => local.HasChange).Name);
        window.FindControl<DataGrid>("OwnedDebugFrames")!.SelectedItem = debugger.Frames.Single(frame => !frame.IsActive);
        await UiTestHost.WaitForAsync(() => debugger.IsInspectingCaller);
        Assert.All(debugger.Locals, local =>
        {
            Assert.False(local.HasChange);
            Assert.Null(local.PreviousValue);
        });
    }
}
