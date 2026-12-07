using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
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
        plot.AnimationsSpeed = TimeSpan.Zero;
        plot.CoreChart.Update(new ChartUpdateParams { Throttling = false });
        await UiTestHost.WaitForAsync(() =>
        {
            using var frame = shell.Window.CaptureRenderedFrame();
            return plot.IsEffectivelyVisible && plot.CoreCanvas.IsValid && plot.CoreCanvas.DrawablesCount > 0;
        });
        editor.ScrollToLine(49);
        await UiTestHost.CaptureAsync(shell.Window, "release-fleet-chart.png", shell.ContentRoot);
    }
}
