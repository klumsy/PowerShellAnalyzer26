using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkbenchStopHistoryUiTests
{
    internal const string NestedScript = """
        function Get-LinkReading {
            $reading = 90
            $probe = 'active sample'
            $reading
        }
        function Invoke-RelaySurvey {
            $reading = 12
            $station = 'North ridge'
            Get-LinkReading
            $reading = 34
            Get-LinkReading
        }
        Invoke-RelaySurvey
        """;

    [AvaloniaFact]
    public async Task ReviewsBothNativeHitsAndKeepsTheirOriginalRulesAfterEditingBreakpoints()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        const string script = "foreach ($reading in 1..3) {\n    Write-Output $reading\n}\n";
        await File.WriteAllTextAsync(files.CallerPath, script, token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        window.SetInspectorPaneWidth(220);
        await vm.OpenDocumentFromPathAsync(files.CallerPath, token);
        var line = await runspace.Session.AddLineBreakpointAsync(files.CallerPath, 2, token);
        var statement = Assert.IsType<BreakpointInfo>(await runspace.Session.ToggleLineBreakpointAsync(files.CallerPath, 2, 5, token));
        var rule = new BreakpointHitFilter(BreakpointHitMode.Exactly, 2);
        const string condition = "$reading -eq 2";
        Assert.True(await runspace.Session.SetLineBreakpointPolicyAsync(line.Id, null, rule, token));
        Assert.True(await runspace.Session.SetLineBreakpointPolicyAsync(statement.Id, condition, rule, token));
        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.HasActiveBreakpointHits);
        var stop = Assert.IsType<DebugStopInfo>(runspace.CurrentDebuggerStop);
        Assert.Equal(2, stop.Breakpoints.Count);
        Assert.Equal(2, stop.Line);
        var inspector = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var launcher = inspector.FindControl<Button>("DebuggerBreakpointHits")!;
        await UiTestHost.WaitForAsync(() => launcher.IsEffectivelyVisible && launcher.IsEffectivelyEnabled && launcher.Bounds.Width > 0);
        var draft = runspace.CommandText = "$reading # not executed";
        Click(window, launcher);
        var dialog = Assert.Single(window.OwnedWindows.OfType<DebuggerStopHistoryWindow>());
        var model = Assert.IsType<DebuggerStopHistoryViewModel>(dialog.DataContext);
        var grid = dialog.FindControl<DataGrid>("StopHistoryBreakpointHits")!;
        var details = dialog.FindControl<SelectableTextBlock>("StopHistoryBreakpointDetails")!;
        var toggle = dialog.FindControl<ToggleButton>("StopHistoryShowBreakpointHits")!;
        dialog.Width = dialog.MinWidth;
        await UiTestHost.WaitForAsync(() => grid.IsEffectivelyVisible && grid.IsKeyboardFocusWithin &&
            dialog.ClientSize.Width == dialog.MinWidth && grid.Bounds.Height > 0);
        foreach (var header in new[] { "ID", "Kind", "Target", "Hits" })
        {
            var label = Assert.Single(grid.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == header);
            Assert.True(label.Bounds.Width >= label.TextLayout.WidthIncludingTrailingWhitespace, $"Clipped hit column: {header}");
        }
        Assert.Equal(stop.StopId, model.SelectedStop?.StopId);
        Assert.Equal("2 reported", model.BreakpointHitSummary);
        Assert.All(model.BreakpointHits, hit => Assert.Equal(("2", "Exactly 2"), (hit.HitCountText, hit.HitRule)));
        Assert.Equal("Line", Assert.Single(model.BreakpointHits, hit => hit.Id == line.Id).Kind);
        var selected = Assert.Single(model.BreakpointHits, hit => hit.Id == statement.Id);
        var row = grid.GetVisualDescendants().OfType<DataGridRow>().Single(item => ReferenceEquals(item.DataContext, selected));
        Click(dialog, row);
        await UiTestHost.WaitForAsync(() => details.Text?.Contains(condition, StringComparison.Ordinal) == true);
        Assert.Contains(":2:5", details.Text!);
        Assert.True(grid.IsReadOnly);
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.Equal(draft, runspace.CommandText);
        dialog.Width = 750;
        dialog.Height = 530;
        await UiTestHost.WaitForAsync(() => dialog.ClientSize == new Size(750, 530));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "debugger-recorded-breakpoint-hits.png", shell.ContentRoot)));
        Click(dialog, toggle);
        Assert.True(model.ShowLocals);
        dialog.Close();

        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !runspace.IsDebuggerStopped);
        Assert.True(await runspace.Session.RemoveBreakpointAsync(line.Id, token));
        Assert.True(await runspace.Session.SetLineBreakpointPolicyAsync(statement.Id, "$false", null, token));
        window.FindControl<MenuItem>("DebuggerStopHistoryMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        dialog = Assert.Single(window.OwnedWindows.OfType<DebuggerStopHistoryWindow>());
        model = Assert.IsType<DebuggerStopHistoryViewModel>(dialog.DataContext);
        Assert.True(model.ShowLocals);
        toggle = dialog.FindControl<ToggleButton>("StopHistoryShowBreakpointHits")!;
        await UiTestHost.WaitForAsync(() => toggle.Bounds.Width > 0);
        Click(dialog, toggle);
        Assert.Equal(2, model.BreakpointHits.Count);
        Assert.Equal(condition, Assert.Single(model.BreakpointHits, hit => hit.Id == statement.Id).Condition);
        Assert.Null(runspace.CurrentDebuggerStop);
        dialog.Close();
    }

    [AvaloniaFact]
    public async Task CallerFramesRemainBrowsableAndComparableAfterCompletingTheWorkbenchRun()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(files.CallerPath, NestedScript, token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        await vm.OpenDocumentFromPathAsync(files.CallerPath, token);
        Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(files.CallerPath, 4, cancellationToken: token));
        await vm.DebugDocumentCommand.ExecuteAsync(null);
        for (var count = 1; count <= 2; count++)
        {
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && runspace.CaptureDebuggerStopHistory().Count == count);
            Assert.Equal(4, runspace.CurrentDebuggerStop!.Line);
            await vm.ContinueDebugCommand.ExecuteAsync(null);
        }
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !runspace.IsDebuggerStopped);
        var draft = runspace.CommandText = "'do not run'";
        var output = runspace.TranscriptBlocks.ToArray();
        var caret = vm.SelectedDocument!.CaretOffset;
        await File.WriteAllTextAsync(files.CallerPath, "# Changed after recording", token);
        shell.Window.FindControl<MenuItem>("DebuggerStopHistoryMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UiTestHost.WaitForAsync(() => shell.Window.OwnedWindows.OfType<DebuggerStopHistoryWindow>().Any());
        var dialog = Assert.Single(shell.Window.OwnedWindows.OfType<DebuggerStopHistoryWindow>());
        dialog.Width = dialog.MinWidth;
        dialog.Height = dialog.MinHeight;
        var model = Assert.IsType<DebuggerStopHistoryViewModel>(dialog.DataContext);
        var list = dialog.FindControl<ListBox>("StopHistoryList")!;
        var picker = dialog.FindControl<ComboBox>("StopHistoryFramePicker")!;
        var source = dialog.FindControl<OwnedCapturedSourceEditor>("StopHistorySource")!;
        await UiTestHost.WaitForAsync(() => list.IsKeyboardFocusWithin && picker.Bounds.Width > 0);
        Assert.Equal("Get-LinkReading", model.SelectedFrame?.Function);
        Assert.Equal("90", Assert.Single(model.SelectedFrame!.Locals, v => v.Name == "reading").Value);

        dialog.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        await UiTestHost.WaitForAsync(() => model.SelectedStop?.Number == 1);
        SelectCaller(expectedLine: 9, expectedValue: "12");
        await UiTestHost.WaitForAsync(() => source.Excerpt is { MarkedLine: 9, IsHistorical: true });
        Assert.Contains("$station = 'North ridge'", source.Excerpt!.Text, StringComparison.Ordinal);
        Click(dialog, dialog.FindControl<Button>("StopHistorySetBaseline")!);
        Assert.Equal("Baseline: Stop 1 #1", model.BaselineLabel);
        Assert.True(list.IsKeyboardFocusWithin);
        dialog.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
        await UiTestHost.WaitForAsync(() => model.SelectedStop?.Number == 2);
        Assert.Same(model.SelectedStop!.ExecutionFrame, model.SelectedFrame);
        Assert.Same(model.SelectedFrame, picker.SelectedItem);
        SelectCaller(expectedLine: 11, expectedValue: "34");
        var comparison = dialog.FindControl<DataGrid>("StopHistoryComparison")!;
        await UiTestHost.WaitForAsync(() => comparison.GetVisualDescendants().OfType<DataGridRow>().Any(row =>
            row.DataContext is DebuggerStopComparison.ComparedLocal { Name: "reading", SelectedValue: "34" } && row.Bounds.Height > 0));
        var reading = Assert.Single(model.ComparisonRows, row => row.Name == "reading");
        Assert.Equal(("12", "34", "Different"), (reading.BaselineValue, reading.SelectedValue, reading.Status));
        Assert.Equal(caret, vm.SelectedDocument!.CaretOffset);
        Assert.Equal(draft, runspace.CommandText);
        Assert.Equal(output, runspace.TranscriptBlocks.ToArray());
        Assert.Null(runspace.CurrentDebuggerStop);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "debugger-caller-history-600.png", shell.ContentRoot)));
        dialog.Close();

        void SelectCaller(int expectedLine, string expectedValue)
        {
            var frame = Assert.Single(model.Frames, frame => frame.Function == "Invoke-RelaySurvey");
            Assert.False(frame.IsExecution);
            picker.SelectedItem = frame;
            Assert.Same(frame, model.SelectedFrame);
            Assert.Equal(expectedLine, frame.Source?.MarkedLine);
            Assert.Equal(expectedValue, Assert.Single(frame.Locals, v => v.Name == "reading").Value);
            Assert.DoesNotContain(frame.Locals, v => v.Name == "probe");
        }
    }

    [AvaloniaFact]
    public async Task NativeHistorySurvivesCompletionAndOrdinaryCommandsAndRespectsTheRunspaceBoundary()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        const string script = """
            $reading = 12; $unit = 'ms'
            $secret = [System.Security.SecureString]::new()
            $reading = 34
            $finished = $true
            "reading: $reading"
            """;
        await File.WriteAllTextAsync(files.CallerPath, script, token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var first = Assert.Single(vm.Runspaces);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var second = Assert.IsType<RunspaceTabViewModel>(vm.SelectedRunspace);
        Assert.NotSame(first, second);
        vm.SelectedRunspace = first;
        window.Width = 1060;
        window.Height = 790;
        window.SetInspectorPaneWidth(220);
        await vm.OpenDocumentFromPathAsync(files.CallerPath, token);
        var document = vm.SelectedDocument!;
        var menu = window.FindControl<MenuItem>("DebuggerStopHistoryMenuItem")!;
        Assert.False(menu.IsEnabled);
        var path = document.SourcePath!;
        Assert.NotNull(await first.Session.ToggleLineBreakpointAsync(path, 3, cancellationToken: token));
        Assert.NotNull(await first.Session.ToggleLineBreakpointAsync(path, 5, cancellationToken: token));
        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => first.IsDebuggerStopped && document.CurrentExecutionLine == 3 && first.HasDebuggerStopHistory);
        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => first.IsDebuggerStopped && document.CurrentExecutionLine == 5 && first.CaptureDebuggerStopHistory().Count == 2);

        Click(window, window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!);
        var inspector = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var history = inspector.FindControl<Button>("DebuggerStopHistoryButton")!;
        var actions = inspector.FindControl<Button>("CallStackActionsButton")!;
        await UiTestHost.WaitForAsync(() => history.IsEffectivelyEnabled && history.IsEffectivelyVisible && history.Bounds.Width > 0);
        Assert.True(history.TranslatePoint(default, window) is { } left && actions.TranslatePoint(default, window) is { } right &&
            left.X + history.Bounds.Width <= right.X);
        var badge = inspector.FindControl<TextBlock>("DebuggerCallStackSelection")!;
        Assert.Equal("#0", badge.Text);
        Assert.True(badge.Bounds.Width >= badge.TextLayout.WidthIncludingTrailingWhitespace);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workbench-debugger-history-button-220.png", shell.ContentRoot)));
        first.CommandText = "$reading # not executed";
        var liveStop = first.CurrentDebuggerStop;
        var frame = first.SelectedCallStackFrame;
        var caret = document.CaretOffset;
        var transcript = first.TranscriptBlocks.ToArray();
        Click(window, history);
        var dialog = await GetDialogAsync();
        var model = Assert.IsType<DebuggerStopHistoryViewModel>(dialog.DataContext);
        Assert.Contains(first.Name, model.ContextLabel);
        Assert.Equal(new long[] { 2, 1 }, model.Stops.Select(stop => stop.Number));
        Assert.Equal("34", Assert.Single(model.SelectedStop!.Locals, local => local.Name == "reading").Value);
        var grid = dialog.FindControl<DataGrid>("StopHistoryLocals")!;
        var source = dialog.FindControl<OwnedCapturedSourceEditor>("StopHistorySource")!;
        var list = dialog.FindControl<ListBox>("StopHistoryList")!;
        await UiTestHost.WaitForAsync(() => list.IsKeyboardFocusWithin);
        dialog.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        await UiTestHost.WaitForAsync(() => source.Excerpt is { MarkedLine: 3, IsHistorical: true } && model.SelectedStop?.Number == 1);
        Assert.Equal("12", Assert.Single(model.SelectedStop!.Locals, local => local.Name == "reading").Value);
        Assert.Equal("<type only>", Assert.Single(model.SelectedStop.Locals, local => local.Name == "secret").Value);
        Assert.True(source.IsReadOnly);
        Assert.True(grid.IsReadOnly);
        Assert.Same(liveStop, first.CurrentDebuggerStop);
        Assert.Same(frame, first.SelectedCallStackFrame);
        Assert.Equal(caret, document.CaretOffset);
        Assert.Equal("$reading # not executed", first.CommandText);
        Assert.Equal(transcript, first.TranscriptBlocks.ToArray());
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "workbench-debugger-stop-history.png", shell.ContentRoot)));

        dialog.Width = dialog.MinWidth;
        dialog.Height = dialog.MinHeight;
        var setBaseline = dialog.FindControl<Button>("StopHistorySetBaseline")!;
        await UiTestHost.WaitForAsync(() => setBaseline.IsEnabled && dialog.ClientSize == new Size(600, 380));
        Click(dialog, setBaseline);
        Assert.Equal("Baseline: Stop 1", model.BaselineLabel);
        Assert.True(list.IsKeyboardFocusWithin);
        dialog.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
        var comparison = dialog.FindControl<DataGrid>("StopHistoryComparison")!;
        await UiTestHost.WaitForAsync(() => model.IsComparing && comparison.IsEffectivelyVisible &&
            comparison.GetVisualDescendants().OfType<DataGridRow>().Any(row =>
                row.DataContext is DebuggerStopComparison.ComparedLocal { Name: "reading", Result: DebuggerStopComparison.Difference.Value } &&
                row.Bounds.Height > 0));
        Assert.Equal("Stop 1 vs Stop 2", model.ComparisonTitle);
        Assert.Equal(("12", "34"), (model.ComparisonRows[0].BaselineValue, model.ComparisonRows[0].SelectedValue));
        Assert.Contains(model.ComparisonRows, row => row is { Name: "finished", Result: DebuggerStopComparison.Difference.OnlySelected });
        Assert.Contains(model.ComparisonRows, row => row is { Name: "secret", IsUncertain: true });
        Assert.DoesNotContain(model.ComparisonRows, row => row.Name == "unit");
        var unchanged = dialog.FindControl<ToggleButton>("StopHistoryShowUnchanged")!;
        Click(dialog, unchanged);
        Assert.Contains(model.ComparisonRows, row => row is { Name: "unit", Status: "Same capture" });
        Click(dialog, unchanged);
        Assert.True(comparison.IsReadOnly);
        Assert.Same(liveStop, first.CurrentDebuggerStop);
        Assert.Same(frame, first.SelectedCallStackFrame);
        Assert.Equal(caret, document.CaretOffset);
        Assert.Equal("$reading # not executed", first.CommandText);
        Assert.Equal(transcript, first.TranscriptBlocks.ToArray());
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "debugger-stop-comparison-600.png", shell.ContentRoot)));
        foreach (var status in new[] { "Different", "Selected only", "Not compared" })
        {
            var cell = Assert.Single(comparison.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text == status && text.Bounds.Width > 0);
            var untrimmed = new TextBlock { Text = status, FontFamily = cell.FontFamily, FontSize = cell.FontSize, FontWeight = cell.FontWeight };
            untrimmed.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(cell.Bounds.Width >= untrimmed.DesiredSize.Width,
                $"\"{status}\" needs {untrimmed.DesiredSize.Width} DIP but only has {cell.Bounds.Width} DIP.");
        }

        vm.SelectedRunspace = second;
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && !menu.IsEnabled);
        Assert.Empty(second.CaptureDebuggerStopHistory());
        Assert.Same(liveStop, first.CurrentDebuggerStop);
        vm.SelectedRunspace = first;
        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !first.IsBusy && menu.IsEnabled);
        first.CommandText = "'later ordinary command'";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !first.IsBusy && menu.IsEnabled);
        Assert.Null(first.CurrentDebuggerStop);

        menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        dialog = await GetDialogAsync();
        Assert.Equal(2, Assert.IsType<DebuggerStopHistoryViewModel>(dialog.DataContext).Stops.Count);
        dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible);
        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => first.IsDebuggerStopped && first.CaptureDebuggerStopHistory().Count == 1);
        var next = Assert.Single(first.CaptureDebuggerStopHistory());
        Assert.Equal(1, next.Number);
        Assert.Equal(3, next.Source?.MarkedLine);
        Assert.NotEqual(liveStop!.StopId, next.StopId);
        await vm.StopCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !first.IsBusy);
        await File.WriteAllTextAsync(path, "# file changed after the recording", token);
        menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        dialog = await GetDialogAsync();
        Assert.Contains("$reading = 12", Assert.IsType<DebuggerStopHistoryViewModel>(dialog.DataContext).SelectedStop?.Source?.Text);
        dialog.Close();

        async Task<DebuggerStopHistoryWindow> GetDialogAsync()
        {
            DebuggerStopHistoryWindow? result = null;
            await UiTestHost.WaitForAsync(() => (result = window.OwnedWindows.OfType<DebuggerStopHistoryWindow>().SingleOrDefault()) is { IsVisible: true });
            return result!;
        }
    }

    [AvaloniaFact]
    public async Task AttachedUnverifiedAndMismatchedStopsNeverArchiveLocalsOrSource()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var local = new DebugVariableInfo("unchecked", "Object", "must not be retained", new object());
        const string path = "/debug.ps1";
        var frame = new DebugCallStackFrameInfo(0, "Invoke-Test", path, 1, 1, "", [local])
        {
            DataTips = new DebugDataTipSnapshot("'must not be retained'", []),
            HasVerifiedLocalScope = true
        };
        var caller = frame with { Index = 1 };
        Record(new(path, 1, 1, "Invoke-Test", "", 0, [], [frame, caller], [local])
            { StopId = 100, IsAttachedRunspace = true });
        Record(new(path, 1, 1, "Invoke-Test", "", 0, [], [frame with { HasVerifiedLocalScope = false }, caller], [local])
            { StopId = 101 });
        Record(new(path, 2, 1, "Invoke-Test", "", 0, [], [frame, caller], [local]) { StopId = 102 });
        var records = runspace.CaptureDebuggerStopHistory();
        Assert.Equal(new long[] { 102, 101, 100 }, records.Select(stop => stop.StopId));
        Assert.All(records.SelectMany(stop => stop.Frames), captured =>
        {
            Assert.Empty(captured.Locals);
            Assert.Null(captured.Source);
            Assert.False(captured.HasVerifiedLocals);
        });

        void Record(DebugStopInfo stop) => runspace.RecordDebuggerStop(8, DebuggerStopArchive.Project(stop), DateTimeOffset.UtcNow);
    }

    private static void Click(TopLevel root, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
    }
}
