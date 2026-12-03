using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed partial class OwnedScriptDebuggerUiTests
{
    [AvaloniaFact]
    public async Task PrivateWatchCompletionEditsOnlyTheDraftAndDoesNotBorrowTheCalleesValue()
    {
        using var files = new ScriptFile("""
            function Invoke-ProbeCaller {
                $report = [pscustomobject]@{ 'Ship name' = 'Tern'; 'Ship status' = 'Ready' }
                Invoke-ProbeCallee
            }
            function Invoke-ProbeCallee {
                $report = [pscustomobject]@{ 'Ship shadow' = 'Wrong frame' }
                Write-Output 'At the stop'
            }
            Invoke-ProbeCaller
            """);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, TestContext.Current.CancellationToken);
        await ToggleLineAsync(shell.ViewModel, 7);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        debugger.Launch();
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        await debugger.ResumeAsync(DebugResumeActionKind.Continue);
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.SelectedFrame?.Line == 7);
        var stop = debugger.StopId;
        var caller = Assert.Single(debugger.Frames, frame => frame.FunctionName == "Invoke-ProbeCaller");
        debugger.SelectedFrame = caller;
        debugger.IsWatchPaneOpen = true;
        var input = window.FindControl<TextBox>("OwnedDebugWatchExpression")!;
        var picker = window.FindControl<WatchCompletionPicker>("OwnedWatchCompletion")!;
        var popup = picker.FindControl<Popup>("WatchSuggestions")!;
        var list = picker.FindControl<ListBox>("WatchSuggestionList")!;
        await UiTestHost.WaitForAsync(() => input.IsEffectivelyVisible);
        Assert.True(input.Focus());
        const string prefix = "$report.'Ship";
        input.Text = prefix + " old'";
        input.CaretIndex = prefix.Length;
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen && list.Bounds.Width > 0);
        Assert.Equal(new[] { "Ship name", "Ship status" }, list.Items.Cast<CompletionSuggestionViewModel>().Select(row => row.DisplayText));
        Assert.True(input.IsFocused);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-watch-completion-640.png", shell.ContentRoot)));
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.Equal("$report.'Ship status'", debugger.WatchExpression);
        Assert.Empty(debugger.Watches);
        Assert.False(popup.IsOpen);
        Assert.Same(caller, debugger.SelectedFrame);
        Assert.Equal(stop, debugger.StopId);
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => debugger.Watches.SingleOrDefault()?.Value == "Ready");
        await debugger.ResumeAsync(DebugResumeActionKind.Continue);
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed");
    }
}
