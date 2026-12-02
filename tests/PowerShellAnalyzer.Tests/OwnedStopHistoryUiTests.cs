using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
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
    public async Task OwnedStopHistoryShowsEarlierNativeValuesWithoutChangingExecutionAndRestartsFresh()
    {
        using var files = new ScriptFile("$reading = 12\n$reading = 34\n'after the stops'\n");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var token = TestContext.Current.CancellationToken;
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var history = Button(window, "OwnedDebugStopHistory");
        Assert.False(history.IsEffectivelyEnabled);
        debugger.Launch();
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        await StepAsync(2);
        await StepAsync(3);

        var realStop = debugger.StopId;
        var activeFrame = debugger.SelectedFrame;
        var draft = debugger.ImmediateDraft = "$reading # left alone";
        var liveSource = debugger.SourceExcerpt;
        var liveLocals = debugger.Locals;
        var goToExecution = Button(window, "OwnedDebugGoToExecution");
        Assert.Equal(new Size(640, 480), window.ClientSize);
        Assert.True(history.TranslatePoint(default, window) is { } left && goToExecution.TranslatePoint(default, window) is { } right &&
            left.X + history.Bounds.Width <= right.X);

        var dialog = await OpenHistoryAsync(window);
        var recording = Assert.IsType<DebuggerStopHistoryViewModel>(dialog.DataContext);
        var list = dialog.FindControl<ListBox>("StopHistoryList")!;
        var locals = dialog.FindControl<DataGrid>("StopHistoryLocals")!;
        var source = dialog.FindControl<OwnedCapturedSourceEditor>("StopHistorySource")!;
        Assert.Equal(new long[] { 3, 2, 1 }, recording.Stops.Select(stop => stop.Number));
        Assert.Equal(3, recording.SelectedStop?.Source?.MarkedLine);
        await UiTestHost.WaitForAsync(() => source.Excerpt is { MarkedLine: 3 });
        await UiTestHost.WaitForAsync(() => list.IsKeyboardFocusWithin);
        var latest = Assert.Single(recording.SelectedStop!.Locals, local => local.Name == "reading");
        Assert.Equal("34", latest.Value);
        Assert.Equal("Changed", latest.Change);
        Assert.Equal("12", latest.Previous);
        Press(dialog, Key.Down, PhysicalKey.ArrowDown);
        await UiTestHost.WaitForAsync(() => recording.SelectedStop?.Number == 2 &&
            source.Excerpt is { MarkedLine: 2, IsHistorical: true, IsExecution: false } &&
            locals.GetVisualDescendants().OfType<DataGridRow>().Any(row =>
                row.DataContext is DebuggerStopArchive.RecordedLocal { Name: "reading", Value: "12" } && row.Bounds.Height > 0));
        Assert.True(source.IsReadOnly);
        Assert.True(locals.IsReadOnly);
        Assert.Equal(realStop, debugger.StopId);
        Assert.Same(activeFrame, debugger.SelectedFrame);
        Assert.Same(liveLocals, debugger.Locals);
        Assert.Same(liveSource, debugger.SourceExcerpt);
        Assert.Equal(draft, debugger.ImmediateDraft);
        Assert.Empty(debugger.Output);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "owned-debugger-stop-history.png", shell.ContentRoot)));
        dialog.Width = dialog.MinWidth;
        dialog.Height = dialog.MinHeight;
        await UiTestHost.WaitForAsync(() => dialog.ClientSize == new Size(600, 380));
        var changeHeader = Assert.Single(locals.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Change");
        Assert.True(changeHeader.Bounds.Width >= changeHeader.TextLayout.WidthIncludingTrailingWhitespace,
            $"Change header has {changeHeader.Bounds.Width} DIP for {changeHeader.TextLayout.WidthIncludingTrailingWhitespace} DIP of text.");
        Click(dialog, Button(dialog, "StopHistorySetBaseline"));
        Assert.Equal("Baseline: Stop 2", recording.BaselineLabel);
        Assert.True(list.IsKeyboardFocusWithin);
        Press(dialog, Key.Up, PhysicalKey.ArrowUp);
        await UiTestHost.WaitForAsync(() => recording.IsComparing &&
            dialog.FindControl<DataGrid>("StopHistoryComparison")!.IsEffectivelyVisible);
        var reading = Assert.Single(recording.ComparisonRows, row => row.Name == "reading");
        Assert.Equal(("12", "34", "Different"), (reading.BaselineValue, reading.SelectedValue, reading.Status));
        Assert.Equal(realStop, debugger.StopId);
        Assert.Equal(draft, debugger.ImmediateDraft);
        Click(dialog, Button(dialog, "StopHistoryClearBaseline"));
        Assert.False(recording.IsComparing);
        await UiTestHost.WaitForAsync(() => locals.IsEffectivelyVisible);
        dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible);

        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed" && debugger.CanRestart);
        Assert.Null(debugger.StopId);
        Assert.Contains("after the stops", debugger.Output);
        dialog = await OpenHistoryAsync(window);
        Assert.Equal(3, Assert.IsType<DebuggerStopHistoryViewModel>(dialog.DataContext).Stops.Count);
        Click(dialog, Button(dialog, "StopHistoryClose"));
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible);

        await debugger.RestartAsync();
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.CaptureStopHistory().Count == 1);
        var restarted = Assert.Single(debugger.CaptureStopHistory());
        Assert.Equal(1, restarted.Number);
        Assert.Equal(1, restarted.Source?.MarkedLine);
        Assert.DoesNotContain(restarted.Locals, local => local.Name == "reading");

        async Task StepAsync(int line)
        {
            var from = debugger.StopId;
            Press(window, Key.F10, PhysicalKey.F10);
            await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != from &&
                debugger.SourceExcerpt?.MarkedLine == line);
        }
    }

    [AvaloniaFact]
    public async Task OwnedStopHistoryBoundsTheNumberAndSizeOfCapturesAndRejectsDuplicateStopIds()
    {
        using var files = new ScriptFile("'placeholder'\n");
        var launcher = new ControlledLauncher();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOwnedScriptDebugLauncher>(launcher));
        var token = TestContext.Current.CancellationToken;
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (_, debugger) = OpenOwned(shell.Window);
        debugger.Launch();
        await launcher.Launched.Task.WaitAsync(token);
        var longText = new string('x', 508) + "\U0001F44D" + new string('x', 100);
        var raw = Enumerable.Range(0, 50).Select(i => new DebugVariableInfo($"capture{i}", "String", longText, new object())).ToArray();
        var frame = new DebugCallStackFrameInfo(0, "Active", files.Path, 1, 1, "", raw) { HasVerifiedLocalScope = true };
        const int finalStop = DebuggerStopArchive.StopLimit + 5;
        for (var id = 1; id <= finalStop; ++id)
        {
            var stop = new DebugStopInfo(files.Path, 1, 1, "Active", "Active", 0, [], [frame], raw) { StopId = id };
            launcher.SendStop(stop);
            launcher.SendStop(stop);
        }
        await UiTestHost.WaitForAsync(() => debugger.StopId == finalStop && debugger.CanBrowseStopHistory);
        var archive = debugger.CaptureStopHistory();
        Assert.Equal(DebuggerStopArchive.StopLimit, archive.Count);
        Assert.Equal(finalStop, archive[0].Number);
        Assert.Equal(6, archive[^1].Number);
        Assert.Equal("32 latest of 37 stops", new DebuggerStopHistoryViewModel(archive, "Test").Summary);
        foreach (var stop in archive)
        {
            Assert.Equal(DebuggerStopArchive.LocalLimit, stop.Locals.Count);
            Assert.Equal(2, stop.OmittedLocals);
            Assert.Null(stop.Source);
            Assert.All(stop.Locals, local => Assert.Equal(new string('x', 508) + "...", local.Value));
        }
    }

    private static async Task<DebuggerStopHistoryWindow> OpenHistoryAsync(Window parent)
    {
        var button = Button(parent, "OwnedDebugStopHistory");
        await UiTestHost.WaitForAsync(() => button.IsEffectivelyEnabled && button.Bounds.Width > 0);
        Click(parent, button);
        DebuggerStopHistoryWindow? dialog = null;
        await UiTestHost.WaitForAsync(() => (dialog = parent.OwnedWindows.OfType<DebuggerStopHistoryWindow>().SingleOrDefault()) is
            { IsVisible: true, Bounds.Width: > 0 });
        return dialog!;
    }
}
