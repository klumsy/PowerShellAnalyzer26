using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsHtmlReportUiTests
{
    [AvaloniaFact]
    public async Task PipelineHtmlCopiesAndSavesTheDisplayedDocumentAtMinimumSize()
    {
        var folder = Directory.CreateTempSubdirectory("psa-pipeline-html-");
        var picker = new Picker();
        var token = TestContext.Current.CancellationToken;
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
            var (window, vm) = (shell.Window, shell.ViewModel);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            var runspace = vm.SelectedRunspace!;
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Html;
            var toolbar = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!.FindControl<Grid>("HtmlOutputBar")!;
            Assert.False(toolbar.IsEffectivelyVisible);
            await window.TransferActiveHtmlAsync(save: true);
            Assert.Null(picker.LastResultsReport);
            const string page = "<html><head><meta charset=\"windows-1252\"></head><body>" +
                "<h1>Relay survey</h1><p>Ridge \u2014 42 dB</p></body></html>";
            await PublishAsync(vm, runspace, page, pipe: true);
            Assert.Contains("Ridge \u2014 42 dB", runspace.HtmlDocumentContent, StringComparison.Ordinal);
            var document = runspace.HtmlDocumentContent;
            var console = runspace.ConsoleTranscript;
            var revision = runspace.LatestExecutionRequestId;
            runspace.CommandText = "'pending repl draft'";

            var save = UiTestHost.FindRequiredDescendant<Button>(window, "SaveHtmlButton");
            await UiTestHost.WaitForAsync(() => toolbar.IsEffectivelyVisible && save.IsEffectivelyVisible);
            var copy = UiTestHost.FindRequiredDescendant<Button>(window, "CopyHtmlSourceButton");
            Assert.False(window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!.FindControl<Button>("CloseResultsHtmlButton")!.IsEffectivelyVisible);
            AssertInside(copy);
            AssertInside(save);
            Assert.True(copy.Focus());
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await UiTestHost.WaitForAsync(() => vm.StatusText == "Copied HTML source.");
            Assert.Equal(document, await window.Clipboard!.TryGetTextAsync());

            var path = Path.Combine(folder.FullName, "survey.html");
            picker.Next = Task.FromResult<string?>(path);
            Click(window, save);
            await UiTestHost.WaitForAsync(() => vm.StatusText == "Saved survey.html.");
            Assert.False(picker.LastResultsReport);
            var bytes = await File.ReadAllBytesAsync(path, token);
            Assert.True(bytes.AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble));
            Assert.Equal(document, await File.ReadAllTextAsync(path, token));
            Assert.Equal(console, runspace.ConsoleTranscript);
            Assert.Equal(revision, runspace.LatestExecutionRequestId);
            Assert.Equal("'pending repl draft'", runspace.CommandText);
            Assert.Equal(RunspaceWorkspaceTab.Html, runspace.SelectedWorkspaceTab);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "html-pipeline-export-minimum.png", shell.ContentRoot)));

            runspace.CommandText = "Clear-Host";
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !runspace.HasHtmlCapture && !toolbar.IsEffectivelyVisible);

            void AssertInside(Control control)
            {
                var bounds = new Rect(control.TranslatePoint(default, toolbar)!.Value, control.Bounds.Size);
                Assert.True(control.IsEffectivelyVisible && bounds.Width >= 22 && bounds.Height >= 22 &&
                    new Rect(toolbar.Bounds.Size).Inflate(0.5).Contains(bounds));
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    [AvaloniaTheory]
    [InlineData("replacement")]
    [InlineData("new capture with identical source")]
    [InlineData("tab round trip")]
    [InlineData("runspace round trip")]
    public async Task AStalePipelineHtmlSaveCannotCreateAFile(string change)
    {
        var folder = Directory.CreateTempSubdirectory("psa-stale-html-");
        var picker = new Picker();
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
            var (window, vm) = (shell.Window, shell.ViewModel);
            var runspace = vm.SelectedRunspace!;
            const string page = "<html><body><p>Original survey</p></body></html>";
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Html;
            await PublishAsync(vm, runspace, page);
            var version = runspace.HtmlSurfaceVersion;
            var path = Path.Combine(folder.FullName, "stale-output.html");
            var late = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            picker.Next = late.Task;
            var pending = window.TransferActiveHtmlAsync(save: true);
            try
            {
                Assert.False(picker.LastResultsReport);
                Assert.False(pending.IsCompleted);
                if (change is "replacement" or "new capture with identical source")
                {
                    var next = change == "replacement" ? page.Replace("Original", "Replacement", StringComparison.Ordinal) : page;
                    await PublishAsync(vm, runspace, next);
                    await UiTestHost.WaitForAsync(() => runspace.HtmlSurfaceVersion != version);
                }
                else if (change == "tab round trip")
                {
                    runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Xml;
                    runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Html;
                }
                else
                {
                    await vm.NewRunspaceCommand.ExecuteAsync(null);
                    Assert.NotSame(runspace, vm.SelectedRunspace);
                    vm.SelectedRunspace = runspace;
                }
                await UiTestHost.WaitForAsync(() => runspace.HasHtmlCapture && runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.Html);
                late.SetResult(path);
                await pending;
                Assert.False(File.Exists(path));
            }
            finally { late.TrySetResult(null); }
        }
        finally { folder.Delete(recursive: true); }
    }

    private static async Task PublishAsync(MainWindowViewModel vm, RunspaceTabViewModel runspace, string page, bool pipe = false)
    {
        runspace.CommandText = $"'{page.Replace("'", "''", StringComparison.Ordinal)}'" + (pipe ? " | Out-PSAhtml" : "");
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.HtmlDocumentContent.Contains(page, StringComparison.Ordinal));
    }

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

            var bar = UiTestHost.FindRequiredDescendant<Grid>(window, "HtmlOutputBar");
            var save = UiTestHost.FindRequiredDescendant<Button>(window, "SaveHtmlButton");
            var close = UiTestHost.FindRequiredDescendant<Button>(window, "CloseResultsHtmlButton");
            await UiTestHost.WaitForAsync(() => bar.IsEffectivelyVisible && save.Bounds.Width > 0 && close.Bounds.Width > 0);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "captured-results-html-report.png", shell.ContentRoot)));
            var path = Path.Combine(folder.FullName, "report.html");
            picker.Next = Task.FromResult<string?>(path);
            Click(window, save);
            await UiTestHost.WaitForAsync(() => vm.StatusText == "Saved report.html.");
            Assert.True(picker.LastResultsReport);
            Assert.Equal(report, await File.ReadAllTextAsync(path, token));
            File.Copy(path, Path.Combine(shell.ContentRoot, "Agentworking", "UiSnapshots", "captured-results-html-report.html"), overwrite: true);
            await File.WriteAllTextAsync(path, "existing file", token);
            await window.TransferActiveHtmlAsync(save: true);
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
            var pending = window.TransferActiveHtmlAsync(save: true);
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
        public bool? LastResultsReport { get; private set; }
        public Task<string?> PickFolderAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickFileAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickSavePathAsync(Window owner, string suggestedName) => Task.FromResult<string?>(null);
        public Task<string?> PickHtmlExportPathAsync(Window owner, bool resultsReport)
        {
            LastResultsReport = resultsReport;
            return Next;
        }
    }
}
