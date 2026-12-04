using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiveChartsCore.Kernel;
using LiveChartsCore.SkiaSharpView.Avalonia;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class CompactChartWorkbenchUiTests
{
    [AvaloniaFact]
    public async Task MinimumChartShowsDataAndDetailsWithoutChangingTheSelectedOutputWhenResized()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        owner.IsFileExplorerVisible = true;
        owner.IsPropertyPaneVisible = true;
        window.SetSidebarPaneWidth(180);
        window.SetInspectorPaneWidth(220);
        var runspace = owner.SelectedRunspace!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Chart;
        runspace.CommandText = """
            1..6 | ForEach-Object { [pscustomobject]@{ Name = ('R{0:D2}' -f $_); Signal = 10 + $_ } }
            """;
        await owner.RunCommandCommand.ExecuteAsync(null);
        var pane = Find<Grid>("ChartPane");
        var tabs = Find<TabControl>("ChartViews");
        await UiTestHost.WaitForAsync(() => window.ClientSize == new Size(window.MinWidth, window.MinHeight) &&
            !runspace.IsBusy && runspace.ChartDataRows.Count == 6 && tabs.IsEffectivelyVisible &&
            tabs.GetVisualDescendants().OfType<CartesianChart>().Any(chart =>
                chart.Name == "VerticalChartPlot" && chart.IsEffectivelyVisible));
        var plot = Find<CartesianChart>("VerticalChartPlot");
        Assert.Equal(runspace.SelectedChartType, Find<ComboBox>("ChartTypePicker").SelectedItem);
        var detailHeight = pane.Bounds.Height;
        var plotHeight = plot.Bounds.Height;
        Assert.True(plotHeight >= 74, $"Chart pane {detailHeight:0.0} DIP left only {plotHeight:0.0} DIP for the plot.");
        plot.AnimationsSpeed = TimeSpan.Zero;
        plot.CoreChart.Update(new ChartUpdateParams { Throttling = false });
        await UiTestHost.WaitForAsync(() =>
        {
            using var frame = window.CaptureRenderedFrame();
            return plot.CoreChart.DrawMarginSize is { Width: >= 30, Height: >= 20 } &&
                plot.CoreCanvas.IsValid && plot.CoreCanvas.DrawablesCount > 0;
        });
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "chart-minimum-plot.png", shell.ContentRoot)));

        var data = Assert.IsType<TabItem>(tabs.Items[1]);
        Click(data);
        await UiTestHost.WaitForAsync(() => data.IsSelected && tabs.GetVisualDescendants().OfType<DataGrid>()
            .Any(grid => grid.IsEffectivelyVisible));
        var grid = Find<DataGrid>("ChartDataGrid");
        var valueHeader = grid.GetVisualDescendants().OfType<DataGridColumnHeader>().Single(header => Equals(header.Content, "Value"));
        AssertInside(valueHeader, grid);
        var list = UiTestHost.FindRequiredDescendant<DataGridRowsPresenter>(grid);
        var row = await WaitForSecondRowAsync();
        Assert.True(list.Bounds.Height >= row.Bounds.Height * 2 - 0.5,
            $"Chart pane {detailHeight:0.0} DIP left only {list.Bounds.Height:0.0} DIP for data rows.");
        var rowTop = row.TranslatePoint(default, list)!.Value.Y;
        Assert.True(rowTop >= 0 && rowTop + row.Bounds.Height <= list.Bounds.Height + 0.5);
        Click(row);
        await UiTestHost.WaitForAsync(() => runspace.SelectedChartDataRow?.OutputNumber == 2);
        var selected = runspace.SelectedChartDataRow!;
        var reveal = Find<Button>("RevealChartSourceButton");
        Assert.True(reveal.IsEffectivelyEnabled);
        AssertInside(reveal, pane);
        AssertInside(Find<ComboBox>("ChartTypePicker"), pane);
        var inspect = Find<Button>("InspectChartSourceButton");
        Assert.True(data.TranslatePoint(new Point(data.Bounds.Width, 0), pane)!.Value.X <
            inspect.TranslatePoint(default, pane)!.Value.X);

        var details = Find<Button>("ChartDetailsButton");
        AssertInside(details, pane);
        Assert.True(details.Focus());
        Press(Key.Enter, PhysicalKey.Enter);
        var flyout = Assert.IsType<Flyout>(details.Flyout);
        await UiTestHost.WaitForAsync(() => flyout.IsOpen);
        var overview = Assert.IsAssignableFrom<Panel>(flyout.Content);
        var close = overview.GetVisualDescendants().OfType<Button>().Single();
        await UiTestHost.WaitForAsync(() => close.IsFocused);
        Assert.Contains(overview.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("6 points", StringComparison.OrdinalIgnoreCase) == true);
        Assert.Contains(overview.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Total: 81");
        var popup = TopLevel.GetTopLevel(close)!;
        popup.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        popup.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && details.IsFocused);
        var screenshot = await UiTestHost.CaptureAsync(window, "chart-minimum-data.png", shell.ContentRoot);
        Assert.True(File.Exists(screenshot));

        window.Width = 1200;
        window.Height = 850;
        await UiTestHost.WaitForAsync(() => !details.IsEffectivelyVisible && Find<Grid>("ChartMetrics").IsEffectivelyVisible);
        Assert.True(data.IsSelected);
        Assert.Same(selected, grid.SelectedItem);
        Assert.Equal(2, runspace.SelectedChartDataRow?.OutputNumber);

        await owner.NewRunspaceCommand.ExecuteAsync(null);
        var other = owner.SelectedRunspace!;
        other.SelectedWorkspaceTab = RunspaceWorkspaceTab.Chart;
        other.CommandText = "[pscustomobject]@{ Name = 'Other'; Signal = 99 }";
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !other.IsBusy && other.ChartDataRows is [{ Value: 99 }] &&
            tabs.IsEffectivelyVisible && tabs.SelectedIndex == 0);
        Assert.Equal(1, runspace.ChartViewIndex);
        Assert.Same(selected, runspace.SelectedChartDataRow);
        owner.SelectedRunspace = runspace;
        await UiTestHost.WaitForAsync(() => data.IsSelected && grid.IsEffectivelyVisible && ReferenceEquals(grid.SelectedItem, selected));
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        await UiTestHost.WaitForAsync(() => details.IsEffectivelyVisible && reveal.IsEffectivelyEnabled);
        var execution = runspace.LatestExecutionRequestId;
        Click(reveal);
        await UiTestHost.WaitForAsync(() => runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.ResultsExplorer &&
            runspace.SelectedResultRow?.OutputIndex == 1);
        Assert.Equal(execution, runspace.LatestExecutionRequestId);

        T Find<T>(string name) where T : Control => UiTestHost.FindRequiredDescendant<T>(window, name);

        async Task<DataGridRow> WaitForSecondRowAsync()
        {
            DataGridRow? found = null;
            await UiTestHost.WaitForAsync(() => (found = grid.GetVisualDescendants().OfType<DataGridRow>()
                .FirstOrDefault(row => row is { Bounds.Height: > 0, DataContext: ChartDataRow { OutputNumber: 2 } })) is not null);
            return found!;
        }

        void Click(Control control)
        {
            var point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }

        void Press(Key key, PhysicalKey physical)
        {
            window.KeyPress(key, RawInputModifiers.None, physical, null);
            window.KeyRelease(key, RawInputModifiers.None, physical, null);
        }
    }

    private static void AssertInside(Control item, Control parent)
    {
        Assert.True(item.IsEffectivelyVisible);
        var bounds = new Rect(item.TranslatePoint(default, parent)!.Value, item.Bounds.Size);
        Assert.True(new Rect(parent.Bounds.Size).Inflate(0.5).Contains(bounds), $"{item.Name} is clipped: {bounds} versus {parent.Bounds.Size}.");
    }
}
