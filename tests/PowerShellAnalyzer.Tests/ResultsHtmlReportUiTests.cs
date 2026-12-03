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

public sealed class ResultsHtmlReportUiTests
{
    [AvaloniaFact]
    public async Task PreviewAndSaveUseCapturedGridOrderAndRestoreThePipelinePage()
    {
        var folder = Directory.CreateTempSubdirectory("psa-result-html-");
        var picker = new Picker();
        var token = TestContext.Current.CancellationToken;
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
            var (window, vm) = (shell.Window, shell.ViewModel);
            window.Width = 1050;
            window.Height = 780;
            var runspace = Assert.Single(vm.Runspaces);
            await PopulateAsync(vm, runspace);
            await UiTestHost.WaitForAsync(() => runspace.HtmlDocumentContent.Contains("Original pipeline page", StringComparison.Ordinal));
            var original = runspace.HtmlDocumentContent;
            runspace.SelectedResultSortColumn = "Watts";
            vm.SetGroupedResultColumnVisible(runspace, "Secret", visible: false);
            vm.SetGroupedResultColumnVisible(runspace, "Value", visible: false);
            vm.SetGroupedResultColumnVisible(runspace, ResultTableColumn.OutputClassKey, visible: false);
            Assert.True(vm.MoveGroupedResultColumn(runspace, "Watts", "Name", after: false));
            var source = runspace.GroupedResultsTreeSource!;
            Assert.All(source.Items, item => Assert.False(item.IsGroupExpanded));
            var console = runspace.ConsoleTranscript;
            var delivery = runspace.LatestExecutionRequestId;
            runspace.CommandText = "'unsubmitted draft'";

            var action = window.FindControl<MenuItem>("PreviewResultsHtmlMenuItem")!;
            Assert.True(action.IsEnabled);
            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await UiTestHost.WaitForAsync(() => runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.Html && runspace.HasResultsHtml);
            var report = runspace.HtmlDocumentContent;
            Assert.Contains("4 of 4 rows", report, StringComparison.Ordinal);
            Assert.Contains("Zone = North / Team = Ops", report, StringComparison.Ordinal);
            Assert.Contains("Zone = South / Team = Ops", report, StringComparison.Ordinal);
            Assert.Contains("&lt;script&gt;literal&lt;/script&gt;", report, StringComparison.Ordinal);
            Assert.DoesNotContain("<script", report, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Archived relay", report, StringComparison.Ordinal);
            Assert.DoesNotContain("private-note", report, StringComparison.Ordinal);
            Assert.DoesNotContain("Original pipeline page", report, StringComparison.Ordinal);
            var table = Assert.Single(runspace.ActiveResultsHtml!.Blocks.OfType<HtmlTableBlock>(), candidate => candidate.Rows.Count == 2);
            Assert.Equal(["Watts", "Name", "Zone", "Team", "Status"], table.Headers);
            Assert.Equal(["11", "24"], table.Rows.Select(row => row[0]));
            Assert.Equal(console, runspace.ConsoleTranscript);
            Assert.Equal(delivery, runspace.LatestExecutionRequestId);
            Assert.Equal("'unsubmitted draft'", runspace.CommandText);

            var bar = UiTestHost.FindRequiredDescendant<Grid>(window, "ResultsHtmlBar");
            var save = UiTestHost.FindRequiredDescendant<Button>(window, "SaveResultsHtmlButton");
            var close = UiTestHost.FindRequiredDescendant<Button>(window, "CloseResultsHtmlButton");
            await UiTestHost.WaitForAsync(() => bar.IsEffectivelyVisible && save.Bounds.Width > 0 && close.Bounds.Width > 0);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "captured-results-html-report.png", shell.ContentRoot)));
            var path = Path.Combine(folder.FullName, "report.html");
            picker.Next = Task.FromResult<string?>(path);
            Click(window, save);
            await UiTestHost.WaitForAsync(() => vm.StatusText.Contains("Saved results report", StringComparison.Ordinal));
            Assert.Equal(report, await File.ReadAllTextAsync(path, token));
            File.Copy(path, Path.Combine(shell.ContentRoot, "Agentworking", "UiSnapshots", "captured-results-html-report.html"), overwrite: true);
            await File.WriteAllTextAsync(path, "existing file", token);
            await window.SaveActiveResultsHtmlAsync();
            Assert.Equal("existing file", await File.ReadAllTextAsync(path, token));
            Assert.Contains("Choose a new file name", vm.StatusText, StringComparison.Ordinal);

            Click(window, close);
            Assert.False(runspace.HasResultsHtml);
            Assert.Equal(original, runspace.HtmlDocumentContent);
            Assert.Equal(RunspaceWorkspaceTab.Html, runspace.SelectedWorkspaceTab);
            Assert.Same(source, runspace.GroupedResultsTreeSource);
        }
        finally { folder.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task GroupMenuUsesTheExactBranchAndAStaleSavePickerCannotWriteIt()
    {
        var folder = Directory.CreateTempSubdirectory("psa-group-html-");
        var picker = new Picker();
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
            var (window, vm) = (shell.Window, shell.ViewModel);
            var runspace = Assert.Single(vm.Runspaces);
            await PopulateAsync(vm, runspace);
            var source = runspace.GroupedResultsTreeSource!;
            source.Expand(new IndexPath(1));
            var groupedGrid = UiTestHost.FindRequiredDescendant<TreeDataGrid>(window, "ResultsTreeGrid");
            var child = source.Items.Single(group => group.GroupKey == "South").Children.Single();
            TreeDataGridRow? row = null;
            await UiTestHost.WaitForAsync(() => (row = groupedGrid.GetVisualDescendants().OfType<TreeDataGridRow>()
                .FirstOrDefault(item => ReferenceEquals(item.Model, child)))?.TryGetCell(0) is { Bounds.Width: > 0 });
            Click(window, row!.TryGetCell(0)!, MouseButton.Right);
            await UiTestHost.WaitForAsync(() => row.ContextMenu?.IsOpen == true);
            var action = Assert.Single(row.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Preview This Group as HTML"));
            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await UiTestHost.WaitForAsync(() => runspace.HasResultsHtml && runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.Html);
            Assert.Contains("Zone = South / Team = Ops", runspace.HtmlDocumentContent, StringComparison.Ordinal);
            Assert.DoesNotContain("Zone = North", runspace.HtmlDocumentContent, StringComparison.Ordinal);
            Assert.Equal("1 of 1 rows", runspace.ActiveResultsHtml!.Coverage);

            var late = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            picker.Next = late.Task;
            var pending = window.SaveActiveResultsHtmlAsync();
            await vm.NewRunspaceCommand.ExecuteAsync(null);
            Assert.False(vm.SelectedRunspace!.HasResultsHtml);
            vm.SelectedRunspace = runspace;
            Assert.True(runspace.HasResultsHtml);
            var path = Path.Combine(folder.FullName, "stale.html");
            late.SetResult(path);
            await pending;
            Assert.False(File.Exists(path));
            runspace.CommandText = "'<html><body><p>Replacement pipeline page</p></body></html>'";
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.HasResultsHtml && runspace.HtmlDocumentContent.Contains("Replacement pipeline page", StringComparison.Ordinal));
        }
        finally { folder.Delete(recursive: true); }
    }

    private static async Task PopulateAsync(MainWindowViewModel vm, RunspaceTabViewModel runspace)
    {
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = """
            '<html><body><p>Original pipeline page</p></body></html>'
            [pscustomobject]@{ Name='Beacon B'; Zone='North'; Team='Ops'; Status='Ready'; Watts=24; Secret='private-note' }
            [pscustomobject]@{ Name='Beacon A'; Zone='North'; Team='Ops'; Status='Ready'; Watts=11; Secret='private-note' }
            [pscustomobject]@{ Name='<script>literal</script>'; Zone='North'; Team='Lab'; Status='Ready'; Watts=83; Secret='private-note' }
            [pscustomobject]@{ Name='Pier'; Zone='South'; Team='Ops'; Status='Ready'; Watts=58; Secret='private-note' }
            [pscustomobject]@{ Name='Archived relay'; Zone='South'; Team='Ops'; Status='Old'; Watts=999; Secret='private-note' }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 6);
        runspace.SetResultGroupingKeys(["Zone", "Team"]);
        Assert.True(await vm.SetGroupedResultFilterAsync(runspace, "Ready", static () => true, TestContext.Current.CancellationToken));
    }

    private static void Click(TopLevel root, Control control, MouseButton button = MouseButton.Left)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        root.MouseDown(point, button);
        root.MouseUp(point, button);
    }

    private sealed class Picker : IWorkspacePathPicker
    {
        public Task<string?> Next { get; set; } = Task.FromResult<string?>(null);
        public Task<string?> PickFolderAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickFileAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickSavePathAsync(Window owner, string suggestedName) => Task.FromResult<string?>(null);
        public Task<string?> PickResultsHtmlPathAsync(Window owner) => Next;
    }
}
