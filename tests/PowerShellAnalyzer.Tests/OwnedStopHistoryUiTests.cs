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
    public async Task CompletedPrivateDebugCanBrowseAndCompareStructuredLocalsFromEarlierStops()
    {
        using var files = new ScriptFile(WorkbenchStopHistoryUiTests.StructuredScript);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        await vm.OpenDocumentFromPathAsync(files.Path, TestContext.Current.CancellationToken);
        await ToggleLineAsync(vm, 3);
        await ToggleLineAsync(vm, 5);
        var (window, debugger) = OpenOwned(shell.Window);
        debugger.Launch();
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.SourceExcerpt?.MarkedLine == 3);
        var oldStop = debugger.StopId;
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.SourceExcerpt?.MarkedLine == 5);
        var newerStop = debugger.StopId;
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed");
        Assert.Contains("99", debugger.Output);
        Assert.Null(debugger.StopId);
        var draft = debugger.ImmediateDraft = "'not evaluated'";

        var history = await OpenHistoryAsync(window);
        var recording = Assert.IsType<DebuggerStopHistoryViewModel>(history.DataContext);
        var latest = Assert.Single(recording.Stops, stop => stop.StopId == newerStop);
        recording.SelectedStop = Assert.Single(recording.Stops, stop => stop.StopId == oldStop);
        Assert.Equal(oldStop, recording.SelectedStop?.StopId);
        var tree = await WorkbenchStopHistoryUiTests.OpenInventoryMembersAsync(history, useKeyboard: false);
        Assert.Equal("11", await WorkbenchStopHistoryUiTests.SelectSampleAsync(history, tree));
        Click(history, Button(history, "StopHistoryBackToLocals"));
        await UiTestHost.WaitForAsync(() => !recording.ShowMembers && history.FindControl<DataGrid>("StopHistoryLocals")!.IsKeyboardFocusWithin);
        Assert.Equal("inventory", recording.SelectedLocal?.Name);
        Click(history, Button(history, "StopHistorySetBaseline"));
        recording.SelectedStop = latest;
        var compare = Button(history, "StopHistoryCompareMembers");
        recording.SelectedComparisonRow = Assert.Single(recording.ComparisonRows, row => row.Name == "inventory");
        await UiTestHost.WaitForAsync(() => compare.IsEffectivelyEnabled && compare.Bounds.Width > 0);
        Click(history, compare);
        await UiTestHost.WaitForAsync(() => recording.ShowMemberDifferences);
        var changed = Assert.Single(recording.ComparisonRows, row => row.IsDifference);
        Assert.Equal((".Signals[\"Samples\"][0]", "11", "99"), (changed.Name, changed.BaselineValue, changed.SelectedValue));
        Assert.Null(debugger.StopId);
        Assert.Equal(draft, debugger.ImmediateDraft);
        history.Close();
    }

    [AvaloniaFact]
    public async Task PrivateBreakpointHitsOpensTheExactCapturedStopWithoutEvaluating()
    {
        using var files = new ScriptFile("$reading = 2\nWrite-Output $reading\n");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        await vm.OpenDocumentFromPathAsync(files.Path, TestContext.Current.CancellationToken);
        await ToggleLineAsync(vm, 2);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        var hits = Button(window, "OwnedDebugBreakpointHits");
        debugger.Launch();
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        Assert.False(hits.IsEffectivelyVisible);
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => hits.IsEffectivelyVisible && hits.IsEffectivelyEnabled && hits.Bounds.Width > 0);
        var exactStop = debugger.StopId;
        var draft = debugger.ImmediateDraft = "$reading # retained";
        var frame = debugger.SelectedFrame;
        Click(window, hits);
        var dialog = Assert.Single(window.OwnedWindows.OfType<DebuggerStopHistoryWindow>());
        var model = Assert.IsType<DebuggerStopHistoryViewModel>(dialog.DataContext);
        var hit = Assert.Single(model.BreakpointHits);
        Assert.True(model.ShowBreakpointHits);
        Assert.Equal(exactStop, model.SelectedStop?.StopId);
        Assert.Equal("1", hit.HitCountText);
        Assert.Equal($"{files.Path}:2", hit.Target);
        Assert.Equal("Line", hit.Kind);
        Assert.Equal(exactStop, debugger.StopId);
        Assert.Equal(draft, debugger.ImmediateDraft);
        Assert.Same(frame, debugger.SelectedFrame);
        Assert.Empty(debugger.Output);
        dialog.Close();
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed");
        Assert.False(hits.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task OwnedHistoryPreservesCallerCapturesIndependentlyOfLiveFrameSelection()
    {
        using var files = new ScriptFile(WorkbenchStopHistoryUiTests.NestedScript);
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        await vm.OpenDocumentFromPathAsync(files.Path, token);
        await ToggleLineAsync(vm, 4);
        var (window, debugger) = OpenOwned(shell.Window);
        debugger.Launch();
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.Location.Contains(":4:", StringComparison.Ordinal));

        var executingFrame = debugger.SelectedFrame;
        var liveLocals = debugger.Locals;
        var liveStop = debugger.StopId;
        debugger.ImmediateDraft = "'leave me alone'";
        var history = await OpenHistoryAsync(window);
        var recording = Assert.IsType<DebuggerStopHistoryViewModel>(history.DataContext);
        var picker = history.FindControl<ComboBox>("StopHistoryFramePicker")!;
        var frame = Assert.Single(recording.Frames, row => row.Function == "Invoke-RelaySurvey");
        picker.SelectedItem = frame;
        var source = history.FindControl<OwnedCapturedSourceEditor>("StopHistorySource")!;
        await UiTestHost.WaitForAsync(() => source.Excerpt is { MarkedLine: 9, IsHistorical: true });
        Assert.Equal("12", Assert.Single(frame.Locals, row => row.Name == "reading").Value);
        Assert.Same(executingFrame, debugger.SelectedFrame);
        Assert.Same(liveLocals, debugger.Locals);
        Assert.Equal(liveStop, debugger.StopId);
        Assert.Equal("'leave me alone'", debugger.ImmediateDraft);
        var go = Button(history, "StopHistoryGoToSource");
        var column = Assert.IsType<DebuggerStopArchive.RecordedSourceTarget>(frame.JumpTarget).Column;
        await UiTestHost.WaitForAsync(() => go.IsEffectivelyVisible && go.IsEffectivelyEnabled && go.Bounds.Width > 0);
        Click(history, go);
        await UiTestHost.WaitForAsync(() => !history.IsVisible && vm.SelectedDocument is { CaretLine: 9 });
        Assert.Equal(column, vm.SelectedDocument!.CaretColumn);
        Assert.Same(executingFrame, debugger.SelectedFrame);
        Assert.Equal(liveStop, debugger.StopId);
        Assert.Equal("'leave me alone'", debugger.ImmediateDraft);

        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != liveStop);
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed");
        history = await OpenHistoryAsync(window);
        recording = Assert.IsType<DebuggerStopHistoryViewModel>(history.DataContext);
        frame = Assert.Single(recording.Frames, row => row.Function == "Invoke-RelaySurvey");
        history.FindControl<ComboBox>("StopHistoryFramePicker")!.SelectedItem = frame;
        Assert.Equal("34", Assert.Single(recording.SelectedFrame!.Locals, row => row.Name == "reading").Value);
        Assert.Null(debugger.StopId);
    }

    [AvaloniaFact]
    public async Task OwnedStopHistoryShowsEarlierNativeValuesWithoutChangingExecutionAndSurvivesRestart()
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
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.CaptureStopHistory().Count == 4);
        var restarted = debugger.CaptureStopHistory()[0];
        Assert.Equal((2L, 4L), (restarted.RunNumber, restarted.Number));
        Assert.Equal(1, restarted.Source?.MarkedLine);
        Assert.DoesNotContain(restarted.Locals, local => local.Name == "reading");
        var newLiveStop = debugger.StopId;
        dialog = await OpenHistoryAsync(window);
        recording = Assert.IsType<DebuggerStopHistoryViewModel>(dialog.DataContext);
        Assert.Equal(new long[] { 2, 1, 1, 1 }, recording.Stops.Select(stop => stop.RunNumber));
        list = dialog.FindControl<ListBox>("StopHistoryList")!;
        await UiTestHost.WaitForAsync(() => list.IsKeyboardFocusWithin);
        Press(dialog, Key.Down, PhysicalKey.ArrowDown);
        await UiTestHost.WaitForAsync(() => recording.SelectedStop is { RunNumber: 1, Number: 3 });
        Assert.Equal("34", Assert.Single(recording.SelectedStop!.Locals, local => local.Name == "reading").Value);
        Assert.Equal(newLiveStop, debugger.StopId);
        dialog.Close();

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
