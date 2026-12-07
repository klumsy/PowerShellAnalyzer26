using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using AvaloniaEdit;
using LiveChartsCore.Kernel;
using LiveChartsCore.SkiaSharpView.Avalonia;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class ReleaseGalleryUiTests
{
    [AvaloniaFact]
    public async Task GalleryShowsMixedGroupExpansionAndStackedSiteCapacity()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var runspace = Assert.Single(vm.Runspaces);
        await OpenDemoAsync(shell, "90a-Fleet-Workbench-Demo.ps1");
        await vm.ParseDocumentCommand.ExecuteAsync(null);
        await ResizeOutputAsync(window, 182);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        var workspace = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(window);

        await vm.RunRegion1Command.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 26);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.SetResultGroupingKeys(["Tier"]);
        await UiTestHost.WaitForAsync(() => runspace.GroupedResultsTreeSource?.Items.Count() == 5);
        var groups = runspace.GroupedResultsTreeSource!;
        Assert.Equal(new[] { "Core", "Data", "Edge", "Operations", "Platform" },
            groups.Items.Select(group => group.GroupKey));
        groups.Expand(new IndexPath(0));
        groups.Expand(new IndexPath(2));
        Assert.Equal(17, groups.Rows.Count);
        groups.RowSelection!.SelectedIndex = new IndexPath(0, 2);
        await UiTestHost.WaitForAsync(() => runspace.SelectedResultRow?["Name"] == "Checkout" &&
            runspace.InspectorEntries.Any(property => property.Name == "P95Ms" && property.DisplayValue == "184"));
        editor.ScrollToLine(40);
        await UiTestHost.CaptureAsync(window, "gallery-fleet-results.png", shell.ContentRoot);

        await vm.RunRegion2Command.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ChartDataRows.Count == 24);
        Assert.Contains(nameof(ChartKind.StackedColumn), runspace.ChartTypeOptions);
        runspace.SelectedChartType = nameof(ChartKind.StackedColumn);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Chart;
        editor.ScrollToLine(68);
        var plot = workspace.FindControl<CartesianChart>("VerticalChartPlot")!;
        await WaitForPlotAsync(window, plot);
        Assert.Equal(new[] { "Ready", "Draining", "Offline" }, plot.Series.Select(series => series.Name));
        Assert.Equal(8, Assert.Single(plot.XAxes).Labels!.Count);
        await UiTestHost.CaptureAsync(window, "gallery-site-capacity.png", shell.ContentRoot);
    }

    [AvaloniaFact]
    public async Task GalleryShowsAnActualBreakpointWithCallStackLocalsAndPinnedWatches()
    {
        const string demo = "90b-Fleet-Debugger-Demo.ps1";
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var runspace = Assert.Single(vm.Runspaces);
        await OpenDemoAsync(shell, demo);
        window.SetInspectorPaneWidth(400);
        await ResizeOutputAsync(window, -140);
        var token = TestContext.Current.CancellationToken;
        var directory = Path.Combine(shell.ContentRoot, "scripts").Replace("'", "''", StringComparison.Ordinal);
        var setup = await runspace.Session.ExecuteAsync(
            new ExecutionRequest($"Set-Location -LiteralPath '{directory}'", AddToHistory: false), token);
        await foreach (var _ in setup.ReadAllAsync(token)) { }
        var document = vm.SelectedDocument!;
        await UiTestHost.WaitForAsync(() => window.GetVisualDescendants()
            .OfType<TextEditor>().Any(editor => editor.Name == "Editor" && editor.IsEffectivelyVisible));
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        Assert.True(editor.TextArea.Focus());
        editor.CaretOffset = document.Text.IndexOf("    $status = ", StringComparison.Ordinal) + 4;
        var line = editor.Document.GetLineByOffset(editor.CaretOffset).LineNumber;
        Press(Key.F9, PhysicalKey.F9);
        await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(line));
        runspace.CommandText = $"./{demo}";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == line);
        Assert.Contains(runspace.CallStackFrames, frame => frame.FunctionName == "Invoke-RolloutCheck");
        Assert.Equal("Test-ServiceBudget", runspace.SelectedCallStackFrame?.FunctionName);
        foreach (var (expression, value) in new[] { ("$overByMs", "34"), ("$withinBudget", "False") })
        {
            runspace.WatchExpressionInput = expression;
            await vm.EvaluateWatchExpressionCommand.ExecuteAsync(null);
            var entry = Assert.Single(runspace.WatchEntries, entry => entry.Expression == expression);
            await UiTestHost.WaitForAsync(() => entry.DisplayValue == value);
            vm.TogglePinWatchEntryCommand.Execute(entry);
        }
        Assert.Equal(2, runspace.PinnedWatchEntries.Count);
        var debugger = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        await UiTestHost.WaitForAsync(() => debugger.IsEffectivelyVisible);
        runspace.IsDebuggerWatchExpanded = false;
        debugger.FindControl<ScrollViewer>("DebuggerDetailsScrollViewer")!.Offset = default;
        Assert.DoesNotContain(shell.ContentRoot, runspace.ConsoleTranscript);
        editor.ScrollToLine(line);
        await UiTestHost.CaptureAsync(window, "gallery-paused-debugger.png", shell.ContentRoot);
        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 2);

        void Press(Key key, PhysicalKey physicalKey)
        {
            window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
            window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
        }
    }

    [AvaloniaFact]
    public async Task FleetBriefingRendersResultsXmlAndChartFromTheSameRunspace()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var path = Path.Combine(shell.ContentRoot, "scripts", "90-Fleet-Briefing-Demo.ps1");
        var workspace = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(shell.Window);
        await vm.OpenDocumentFromPathAsync(path, TestContext.Current.CancellationToken);
        await vm.ParseDocumentCommand.ExecuteAsync(null);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);

        await vm.RunRegion1Command.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 7);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.SetResultGroupingKeys(["Tier"]);
        var groups = runspace.GroupedResultsTreeSource!;
        Assert.Equal("Core", groups.Items.First().GroupKey);
        groups.Expand(new IndexPath(0));
        groups.Expand(new IndexPath(1));
        groups.Expand(new IndexPath(2));
        groups.RowSelection!.SelectedIndex = new IndexPath(0, 1);
        await UiTestHost.WaitForAsync(() => runspace.SelectedResultRow?["Name"] == "Checkout" &&
            runspace.InspectorEntries.Any(property => property.Name == "P95Ms" && property.DisplayValue == "184"));
        editor.ScrollToLine(21);
        await UiTestHost.CaptureAsync(shell.Window, "release-fleet-results.png", shell.ContentRoot);

        await vm.RunRegion2Command.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.XmlText.Contains("wave-07", StringComparison.Ordinal));
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Xml;
        editor.ScrollToLine(35);
        await UiTestHost.CaptureAsync(shell.Window, "release-fleet-xml.png", shell.ContentRoot);

        await vm.RunRegion3Command.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ChartDataRows.Count == 7);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Chart;
        var plot = workspace.FindControl<CartesianChart>("VerticalChartPlot")!;
        await WaitForPlotAsync(shell.Window, plot);
        editor.ScrollToLine(49);
        await UiTestHost.CaptureAsync(shell.Window, "release-fleet-chart.png", shell.ContentRoot);
    }

    private static async Task OpenDemoAsync(UiShellHandle shell, string fileName)
    {
        var vm = shell.ViewModel;
        var starter = vm.SelectedDocument;
        await vm.OpenDocumentFromPathAsync(Path.Combine(shell.ContentRoot, "scripts", fileName),
            TestContext.Current.CancellationToken);
        await vm.CloseDocumentCommand.ExecuteAsync(starter);
        vm.IsFileExplorerVisible = false;
        shell.Window.SetInspectorPaneWidth(300);
    }

    private static async Task ResizeOutputAsync(Window window, double distance)
    {
        var splitter = UiTestHost.FindRequiredDescendant<GridSplitter>(window, "EditorSplitter");
        await UiTestHost.WaitForAsync(() => splitter.Bounds.Width > 0);
        var point = splitter.TranslatePoint(new Point(splitter.Bounds.Width / 2, splitter.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseMove(point + new Vector(0, distance));
        window.MouseUp(point + new Vector(0, distance), MouseButton.Left);
    }

    private static Task WaitForPlotAsync(Window window, CartesianChart plot)
    {
        plot.AnimationsSpeed = TimeSpan.Zero;
        plot.CoreChart.Update(new ChartUpdateParams { Throttling = false });
        return UiTestHost.WaitForAsync(() =>
        {
            using var frame = window.CaptureRenderedFrame();
            return plot.IsEffectivelyVisible && plot.CoreCanvas.IsValid && plot.CoreCanvas.DrawablesCount > 0;
        });
    }
}
