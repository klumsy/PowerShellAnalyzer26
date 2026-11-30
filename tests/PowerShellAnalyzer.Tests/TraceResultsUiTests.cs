using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class TraceResultsUiTests
{
    [AvaloniaFact]
    public async Task TraceLimitIsVisibleAndClosingTracePreservesTheHierarchy()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.SelectedResultExplorerMode = ResultExplorerMode.Hierarchical;
        var view = FindView(shell);
        runspace.RecordTracepointHit(new TracepointHitEvent(new TracepointHit(4, 1, string.Empty, 0,
            "Marker only", []), DateTimeOffset.UtcNow));
        runspace.ReportTracepointLimit(1000);
        await ToggleTraceAsync(shell);
        await UiTestHost.WaitForAsync(() => view.GetVisualDescendants().OfType<TextBlock>().Any(block =>
            block.IsEffectivelyVisible && block.Text?.StartsWith("Capture limit reached", StringComparison.Ordinal) == true));
        Assert.False(view.FindControl<Button>("TraceGoToSource")!.IsEffectivelyEnabled);
        Assert.False(view.FindControl<DataGrid>("TraceValuesGrid")!.IsEffectivelyVisible);
        await ToggleTraceAsync(shell);
        await UiTestHost.WaitForAsync(() => !view.IsEffectivelyVisible && runspace.ShowHierarchicalResults);
        Assert.Equal(ResultExplorerMode.Hierarchical, runspace.SelectedResultExplorerMode);
    }

    [AvaloniaFact]
    public async Task RendersLiveCapturesSeparatelyAndKeepsThemInTheOriginatingRunspace()
    {
        using var barrier = new PipelineTestBarrier();
        var folder = Directory.CreateTempSubdirectory("psa-trace-ui-");
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            var first = Assert.Single(vm.Runspaces);
            var scriptPath = Path.Combine(folder.FullName, "streaming.ps1");
            await File.WriteAllTextAsync(scriptPath, $$"""
                $reading = 73
                $null = $reading
                {{barrier.WaitScript}}
                'pipeline-only'
                """, TestContext.Current.CancellationToken);
            await ConfigureTracepointAsync(shell, scriptPath, 2, "private capture", ["reading"]);

            first.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
            await ToggleTraceAsync(shell);
            await vm.DebugDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => barrier.IsReached && first.TraceCaptures.Count == 1 && first.IsBusy);
            var capture = Assert.Single(first.TraceCaptures);
            Assert.False(first.IsDebuggerStopped);
            Assert.Empty(first.ResultRows);
            Assert.Equal("73", Assert.Single(capture.Values).DisplayValue);

            await vm.NewRunspaceCommand.ExecuteAsync(null);
            var second = vm.SelectedRunspace!;
            Assert.NotSame(first, second);
            second.CommandText = "'second-only'";
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !second.IsBusy && second.ResultRows.Count == 1);
            Assert.Empty(second.TraceCaptures);
            Assert.False(second.IsTraceResultsMode);
            barrier.Release();
            await UiTestHost.WaitForAsync(() => !first.IsBusy && first.ResultRows.Count == 1);
            Assert.Same(capture, Assert.Single(first.TraceCaptures));
            Assert.Equal("pipeline-only", Assert.Single(first.ResultRows));
            Assert.DoesNotContain("private capture", first.ConsoleTranscript, StringComparison.Ordinal);

            vm.SelectedRunspace = first;
            await UiTestHost.WaitForAsync(() => FindView(shell).IsEffectivelyVisible &&
                ReferenceEquals(FindView(shell).FindControl<DataGrid>("TraceCaptureGrid")!.SelectedItem, capture));
            Assert.Same(capture, first.SelectedTraceCapture);
            first.CommandText = "'new execution'";
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !first.IsBusy && first.TraceCaptures.Count == 0);
            Assert.Null(first.SelectedTraceCapture);
            Assert.True(first.IsTraceResultsMode);
            Assert.Equal("new execution", Assert.Single(first.ResultRows));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task SelectsCaptureAndRevealsSourceAtWideAndCompactWidths()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var scripts = Path.Combine(shell.ContentRoot, "scripts");
        var path = Path.Combine(scripts, "97-Tracepoints-Demo.ps1");
        await shell.ViewModel.OpenFolderAsync(scripts);
        const int traceLine = 9;
        await ConfigureTracepointAsync(shell, path, traceLine, "Station scan", ["station", "latencyMs", "state"], useDialog: true);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        await shell.ViewModel.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.TraceCaptures.Count == 3 && runspace.ResultRows.Count == 3);
        Assert.False(runspace.IsDebuggerStopped);

        var view = FindView(shell);
        await ToggleTraceAsync(shell);
        var captures = view.FindControl<DataGrid>("TraceCaptureGrid")!;
        var values = view.FindControl<DataGrid>("TraceValuesGrid")!;
        await UiTestHost.WaitForAsync(() => captures.IsEffectivelyVisible && captures.Bounds.Width > 0 &&
            captures.GetVisualDescendants().OfType<DataGridRow>().Any(row =>
                row.DataContext is TracepointHitViewModel { Number: 3 } && row.Bounds.Height > 0));
        var third = captures.GetVisualDescendants().OfType<DataGridRow>()
            .Single(row => row.DataContext is TracepointHitViewModel { Number: 3 });
        var point = third.TranslatePoint(new Point(60, third.Bounds.Height / 2), shell.Window)!.Value;
        shell.Window.MouseDown(point, MouseButton.Left);
        shell.Window.MouseUp(point, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => runspace.SelectedTraceCapture?.Number == 3 &&
            values.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Degraded"));
        Assert.Equal("146", runspace.SelectedTraceCapture!.Values.Single(value => value.Name == "latencyMs").DisplayValue);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debugger-trace-captures.png", shell.ContentRoot)));

        var source = view.FindControl<Button>("TraceGoToSource")!;
        var document = shell.ViewModel.SelectedDocument!;
        document.CaretLine = 2;
        ((IInvokeProvider)new ButtonAutomationPeer(source)).Invoke();
        await UiTestHost.WaitForAsync(() => document.CaretLine == traceLine);

        shell.Window.Width = 800;
        shell.Window.SetSidebarPaneWidth(640);
        shell.Window.SetInspectorPaneWidth(640);
        var layout = view.FindControl<Grid>("TraceCaptureLayout")!;
        var list = view.FindControl<Border>("TraceCaptureList")!;
        var details = view.FindControl<Border>("TraceCaptureDetails")!;
        await UiTestHost.WaitForAsync(() => layout.Bounds.Width <= 280 && Grid.GetRow(details) == 2 && details.Bounds.Height > 0);
        Assert.True(list.Bounds.Bottom <= details.Bounds.Top);
        Assert.InRange(values.Columns.Sum(column => column.ActualWidth), 195, values.Bounds.Width + 1);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debugger-trace-compact.png", shell.ContentRoot)));

        await ToggleTraceAsync(shell);
        await UiTestHost.WaitForAsync(() => !view.IsEffectivelyVisible);
        Assert.Equal(3, runspace.ResultRows.Count);
        Assert.Equal(3, runspace.TraceCaptures.Count);
    }

    private static TraceResultsView FindView(UiShellHandle shell) =>
        shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!.FindControl<TraceResultsView>("TraceResults")!;

    private static async Task ToggleTraceAsync(UiShellHandle shell)
    {
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var toggle = workspace.FindControl<ToggleButton>("TraceResultsToggle")!;
        await UiTestHost.WaitForAsync(() => toggle.IsEffectivelyVisible && toggle.Bounds.Width > 0);
        Assert.True(toggle.Focus());
        shell.Window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        shell.Window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    }

    private static async Task ConfigureTracepointAsync(
        UiShellHandle shell, string path, int line, string message, IReadOnlyList<string> variables, bool useDialog = false)
    {
        var vm = shell.ViewModel;
        await vm.OpenDocumentFromPathAsync(path);
        vm.SelectedDocument!.CaretLine = line;
        await vm.ToggleBreakpointCommand.ExecuteAsync(null);
        var runspace = vm.SelectedRunspace!;
        var breakpoint = Assert.Single(runspace.Breakpoints);
        if (!useDialog)
        {
            Assert.Null(await vm.ApplyBreakpointTracepointAsync(runspace, breakpoint, new TracepointInfo(message, variables)));
        }
        else
        {
            shell.Window.FindControl<MenuItem>("BreakpointsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var manager = Assert.Single(shell.Window.OwnedWindows.OfType<BreakpointsWindow>());
            manager.FindControl<DataGrid>("BreakpointGrid")!.SelectedItem = breakpoint;
            var edit = manager.FindControl<Button>("EditTracepointButton")!;
            await UiTestHost.WaitForAsync(() => edit.IsEffectivelyEnabled);
            ((IInvokeProvider)new ButtonAutomationPeer(edit)).Invoke();
            var dialog = Assert.Single(manager.OwnedWindows.OfType<TracepointWindow>());
            dialog.FindControl<TextBox>("TracepointMessageInput")!.Text = message;
            dialog.FindControl<TextBox>("TracepointVariablesInput")!.Text = string.Join(", ", variables);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "debugger-tracepoint-setup.png", shell.ContentRoot)));
            ((IInvokeProvider)new ButtonAutomationPeer(dialog.FindControl<Button>("ApplyTracepointButton")!)).Invoke();
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && breakpoint.IsTracepoint);
            manager.Close();
        }
        Assert.Equal(new[] { line }, vm.SelectedDocument!.TracepointLines);
        Assert.False(vm.SelectedDocument.HasStoppingBreakpoints);
    }
}
