using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed partial class OwnedScriptDebuggerUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImmediateStreamsAndCancelsWhilePreservingThePrivateStopAndNewDraft(bool keyboardCancel)
    {
        using var files = new ScriptFile("$reading = 21\n'script started after the stop'\n");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var token = TestContext.Current.CancellationToken;
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var launch = Button(window, "OwnedDebugLaunch");
        await UiTestHost.WaitForAsync(() => launch.Bounds.Width > 0);
        Click(window, launch);
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        var entry = debugger.StopId;
        Press(Key.F10, PhysicalKey.F10);
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != entry && debugger.Location.Contains(":2:"));
        var stop = debugger.StopId;
        var input = window.FindControl<TextBox>("OwnedDebugImmediateInput")!;
        var output = window.FindControl<TextBox>("OwnedDebugImmediateOutput")!;
        var action = Button(window, "OwnedDebugImmediateAction");
        Press(Key.I, PhysicalKey.I, RawInputModifiers.Control | RawInputModifiers.Alt);
        await UiTestHost.WaitForAsync(() => debugger.IsImmediatePaneOpen && input.IsFocused && action.Bounds.Width > 0);
        var actionWidth = action.Bounds.Width;
        window.KeyTextInput("$reading * 2");
        Press(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
        Assert.Contains('\n', input.Text!);
        Assert.Empty(debugger.ImmediateTranscript);
        window.KeyTextInput("$Host.UI.WriteLine('Measuring...'); Start-Sleep -Seconds 15; 'unexpected tail'");
        Press(Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => output.Text?.Contains("\n42\nMeasuring...\n", StringComparison.Ordinal) == true &&
            Equals(action.Content, "Cancel Eval") && action.IsEffectivelyEnabled);
        Assert.Equal(actionWidth, action.Bounds.Width, 1);
        Assert.True(output.Bounds.Height >= 28);
        Assert.False(debugger.CanResume);
        Assert.False(debugger.CanDetach);
        Assert.False(debugger.CanRestart);
        Press(Key.F10, PhysicalKey.F10);
        Assert.Equal(stop, debugger.StopId);
        Assert.DoesNotContain("Measuring...", debugger.Output);

        const string draft = "$reading + 1";
        window.KeyTextInput(draft);
        Assert.Equal(draft, input.Text);
        if (keyboardCancel)
        {
            Press(Key.F5, PhysicalKey.F5, RawInputModifiers.Shift);
        }
        else
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-immediate-running-640.png", shell.ContentRoot)));
            Click(window, action);
        }
        await UiTestHost.WaitForAsync(() => debugger.CanResume && Equals(action.Content, "Eval") &&
            output.Text?.Contains("[Evaluation canceled]", StringComparison.Ordinal) == true, timeoutMs: 4000);
        Assert.Equal(stop, debugger.StopId);
        Assert.Equal(draft, input.Text);
        Assert.DoesNotContain("\nunexpected tail\n", debugger.ImmediateTranscript);
        Assert.Equal(actionWidth, action.Bounds.Width, 1);
        if (!keyboardCancel)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-immediate-canceled-640.png", shell.ContentRoot)));
        }

        Assert.True(input.Focus());
        Press(Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => debugger.CanResume && output.Text?.Contains("\n22\n", StringComparison.Ordinal) == true);
        Press(Key.F5, PhysicalKey.F5);
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed");
        Assert.Contains("script started after the stop", debugger.Output);
        Assert.DoesNotContain("Measuring...", debugger.Output);
        Assert.Contains("\n22\n", debugger.ImmediateTranscript);
        Click(window, window.FindControl<ToggleButton>("OwnedDebugImmediateToggle")!);
        await UiTestHost.WaitForAsync(() => window.FindControl<TextBox>("OwnedDebugOutput")!.IsEffectivelyVisible);
        Assert.False(output.IsEffectivelyVisible);

        void Press(Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None)
        {
            window.KeyPress(key, mods, physical, null);
            window.KeyRelease(key, mods, physical, null);
        }
    }
}
