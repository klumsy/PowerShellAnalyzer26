using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed partial class OwnedScriptDebuggerUiTests
{
    [AvaloniaFact]
    public async Task BreakOnErrorsStopsAtTheSavedLineAndSurvivesPrivateRestart()
    {
        using var files = new ScriptFile(
            "$station = 'North Relay'\n$signal = 41\nWrite-Error 'Telemetry timeout'\n'retry scheduled'\n");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var token = TestContext.Current.CancellationToken;
        var owner = Assert.Single(shell.ViewModel.Runspaces);
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var setting = window.FindControl<CheckBox>("OwnedDebugBreakOnErrors")!;
        var badge = window.FindControl<Border>("OwnedDebugErrorPolicyBadge")!;
        await UiTestHost.WaitForAsync(() => setting.Bounds.Width > 0);
        Assert.False(debugger.BreakOnErrors);
        Assert.False(badge.IsEffectivelyVisible);
        Click(window, setting);
        Assert.True(debugger.BreakOnErrors);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-error-launch-640.png", shell.ContentRoot)));
        Click(window, Button(window, "OwnedDebugLaunch"));
        await WaitForEntryAsync();
        var error = await ReachErrorAsync();
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-error-stop-640.png", shell.ContentRoot)));

        var input = window.FindControl<TextBox>("OwnedDebugImmediateInput")!;
        Press(window, Key.I, PhysicalKey.I, RawInputModifiers.Control | RawInputModifiers.Alt);
        await UiTestHost.WaitForAsync(() => input.IsFocused);
        window.KeyTextInput("Write-Error 'separate immediate error'");
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => debugger.CanResume &&
            debugger.ImmediateTranscript.Contains("separate immediate error", StringComparison.Ordinal));
        Assert.Equal(error, debugger.StopId);

        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed with errors" && debugger.CanRestart);
        Assert.Contains("Telemetry timeout", debugger.Output);
        Assert.Contains("retry scheduled", debugger.Output);
        Assert.DoesNotContain("separate immediate error", debugger.Output);

        var errors = Button(window, "OwnedRuntimeErrorsButton");
        await UiTestHost.WaitForAsync(() => errors.IsEffectivelyVisible && errors.Bounds.Width > 0);
        Click(window, errors);
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<RuntimeErrorsWindow>().Any());
        var details = Assert.Single(window.OwnedWindows.OfType<RuntimeErrorsWindow>());
        var capture = Assert.Single(Assert.IsType<RuntimeErrorsViewModel>(details.DataContext).Errors);
        Assert.Contains("Telemetry timeout", capture.Error.Message);
        Assert.Contains(": line 3", capture.Error.ScriptStack);
        Assert.Null(capture.SourcePreview);
        Assert.False(details.FindControl<Button>("RuntimeErrorGoToSource")!.IsVisible);
        details.Close();

        Click(window, Button(window, "OwnedDebugRestart"));
        await WaitForEntryAsync();
        Assert.False(errors.IsEffectivelyVisible);
        Assert.NotEqual(error, await ReachErrorAsync());
        Click(window, Button(window, "OwnedDebugStop"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Stopped");
        Assert.DoesNotContain("retry scheduled", debugger.Output);
        Assert.False(owner.BreakOnErrors);
        Assert.Same(owner, Assert.Single(shell.ViewModel.Runspaces));

        async Task WaitForEntryAsync()
        {
            await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.SelectedFrame is { IsActive: true, Line: 1 });
            Assert.False(setting.IsEffectivelyVisible);
            Assert.True(badge.IsEffectivelyVisible);
        }

        async Task<long?> ReachErrorAsync()
        {
            Click(window, Button(window, "OwnedDebugContinue"));
            await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.SelectedFrame is { IsActive: true, Line: 3 });
            Assert.Equal(files.Path, debugger.SelectedFrame!.SourcePath);
            Assert.Contains(debugger.Locals, local => local.Name == "signal" && local.Value.Contains("41", StringComparison.Ordinal));
            Assert.DoesNotContain("retry scheduled", debugger.Output);
            return debugger.StopId;
        }
    }
}
