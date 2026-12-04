using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsCsvExportUiTests
{
    private const string Fixture = """
        [pscustomobject]@{Team='Relay'; Score=1; Note='east'; Hidden='not exported'}
        [pscustomobject]@{Team='Harbor'; Score=20; Note='north, west'; Hidden='not exported'}
        [pscustomobject]@{Team='Harbor'; Score=-3; Note='=1+1'; Hidden='not exported'}
        """;

    [AvaloniaFact]
    public async Task ExportUsesOnlyMatchingCapturedRowsEvenWhenTheGroupIsFolded()
    {
        using var folder = new ExportFolder();
        var picker = new ExportPicker();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var token = TestContext.Current.CancellationToken;
        await RunAsync(shell, runspace);
        runspace.SetResultGroupingKeys(["Team"]);
        Assert.True(await vm.SetGroupedResultFilterAsync(runspace, "Harbor west", static () => true, token));
        Assert.False(Assert.Single(runspace.GroupedResultsTreeSource!.Items).IsGroupExpanded);
        Assert.Equal(3, runspace.ResultRows.Count);
        var path = folder.PathFor("filtered.csv");
        picker.Replies.Enqueue(Task.FromResult<string?>(path));
        await vm.ExportGroupedResultsCommand.ExecuteAsync(null);
        var contents = await File.ReadAllTextAsync(path, token);
        Assert.Contains("\"north, west\"", contents, StringComparison.Ordinal);
        Assert.DoesNotContain("Relay", contents, StringComparison.Ordinal);
        Assert.DoesNotContain("=1+1", contents, StringComparison.Ordinal);
        Assert.Contains("Exported 1 results", vm.StatusText);
    }

    [AvaloniaFact]
    public async Task HeaderMenuExportsCapturedGroupsAndColumnsWithoutChangingSelection()
    {
        using var folder = new ExportFolder();
        var picker = new ExportPicker();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var window = shell.Window;
        window.Width = 700;
        window.Height = 700;
        Assert.False(vm.ExportGroupedResultsCommand.CanExecute(null));
        await RunAsync(shell, runspace);
        runspace.SetResultGroupingKeys(["Team"]);
        runspace.SelectedResultSortColumn = "Score";
        vm.SetGroupedResultColumnVisible(runspace, ResultTableColumn.OutputClassKey, visible: false);
        vm.SetGroupedResultColumnVisible(runspace, "Hidden", visible: false);
        Assert.True(vm.MoveGroupedResultColumn(runspace, "Score", "Team", after: false));
        var source = runspace.GroupedResultsTreeSource!;
        source.Expand(0);
        source.RowSelection!.SelectedIndex = new IndexPath(0, 0);
        var selected = runspace.SelectedResultRow;
        var inspector = runspace.SelectedInspectorTarget;
        var transcript = runspace.TranscriptBlocks.ToArray();
        Assert.True(vm.ExportGroupedResultsCommand.CanExecute(null));

        var grid = UiTestHost.FindRequiredDescendant<TreeDataGrid>(window, "ResultsTreeGrid");
        TreeDataGridColumnHeader? header = null;
        await UiTestHost.WaitForAsync(() => (header = grid.GetVisualDescendants().OfType<TreeDataGridColumnHeader>()
            .FirstOrDefault(candidate => Equals(candidate.Header, "Score") && candidate.IsEffectivelyVisible && candidate.Bounds.Width > 0)) is not null);
        Assert.True(header!.Focus());
        window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
        window.KeyRelease(Key.F10, RawInputModifiers.None, PhysicalKey.F10, null);
        await UiTestHost.WaitForAsync(() => grid.ContextMenu?.IsOpen == true);
        var menu = grid.ContextMenu!;
        var action = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Export Grouped Results as CSV..."));
        await UiTestHost.WaitForAsync(() => action.IsEffectivelyVisible && action.Bounds.Width > 0);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-export-menu-700.png", shell.ContentRoot)));
        var path = folder.PathFor("report.csv");
        picker.Replies.Enqueue(Task.FromResult<string?>(path));
        Click(action);
        await UiTestHost.WaitForAsync(() => File.Exists(path) && !vm.ExportGroupedResultsCommand.IsRunning);
        var token = TestContext.Current.CancellationToken;
        var contents = await File.ReadAllTextAsync(path, token);
        Assert.Equal("Score,Team,Note\r\n-3,Harbor,\"'=1+1\"\r\n20,Harbor,\"north, west\"\r\n1,Relay,east\r\n", contents);
        Assert.EndsWith(".csv", Assert.Single(picker.Suggestions));
        Assert.Contains("Exported 3 results", vm.StatusText);
        Assert.Same(selected, runspace.SelectedResultRow);
        Assert.Same(inspector, runspace.SelectedInspectorTarget);
        Assert.Same(source, runspace.GroupedResultsTreeSource);
        Assert.Equal(transcript, runspace.TranscriptBlocks.ToArray());
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-export-completed-700.png", shell.ContentRoot)));

        picker.Replies.Enqueue(Task.FromResult<string?>(path));
        await vm.ExportGroupedResultsCommand.ExecuteAsync(null);
        Assert.Equal(contents, await File.ReadAllTextAsync(path, token));
        Assert.Contains("Choose a new file name", vm.StatusText);
        Assert.Single(folder.Root.EnumerateFileSystemInfos());
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FileMenuAndLatePickerReplyDoNotExportAReplacementProjection(bool switchRunspace)
    {
        using var folder = new ExportFolder();
        var picker = new ExportPicker();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        await RunAsync(shell, runspace);
        var file = shell.Window.FindControl<MenuItem>("FileMenu")!;
        var action = shell.Window.FindControl<MenuItem>("ExportGroupedResultsMenuItem")!;
        var reply = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        picker.Replies.Enqueue(reply.Task);
        Click(file);
        await UiTestHost.WaitForAsync(() => action.IsEffectivelyVisible && action.IsEffectivelyEnabled && action.Bounds.Width > 0);
        Click(action);
        await UiTestHost.WaitForAsync(() => picker.Suggestions.Count == 1 && vm.ExportGroupedResultsCommand.IsRunning);
        var pending = Assert.IsAssignableFrom<Task>(vm.ExportGroupedResultsCommand.ExecutionTask);
        if (switchRunspace)
        {
            await vm.NewRunspaceCommand.ExecuteAsync(null);
            await RunAsync(shell, Assert.IsType<RunspaceTabViewModel>(vm.SelectedRunspace));
        }
        else
        {
            vm.SetGroupedResultColumnVisible(runspace, "Hidden", visible: false);
        }
        var path = folder.PathFor("stale.csv");
        reply.SetResult(path);
        await pending;
        Assert.False(File.Exists(path));
        vm.SelectedRunspace = runspace;

        picker.Replies.Enqueue(Task.FromResult<string?>(null));
        await vm.ExportGroupedResultsCommand.ExecuteAsync(null);
        Assert.Equal(2, picker.Suggestions.Count);
        Assert.Empty(folder.Root.EnumerateFileSystemInfos());
        Click(file);
        await UiTestHost.WaitForAsync(() => action.IsEffectivelyVisible && action.IsEffectivelyEnabled);
        runspace.IsTraceResultsMode = true;
        Assert.False(action.IsEffectivelyEnabled);
        Assert.False(vm.ExportGroupedResultsCommand.CanExecute(null));
        runspace.IsTraceResultsMode = false;
        Assert.True(action.IsEffectivelyEnabled);
        runspace.IsHierarchicalResultsMode = true;
        Assert.False(action.IsEffectivelyEnabled);
        Assert.False(vm.ExportGroupedResultsCommand.CanExecute(null));
        runspace.IsHierarchicalResultsMode = false;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Console;
        Assert.False(vm.ExportGroupedResultsCommand.CanExecute(null));
    }

    private static async Task RunAsync(UiShellHandle shell, RunspaceTabViewModel runspace)
    {
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = Fixture;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 3);
    }

    private static void Click(Control control)
    {
        var host = TopLevel.GetTopLevel(control)!;
        var position = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), host)!.Value;
        host.MouseDown(position, MouseButton.Left);
        host.MouseUp(position, MouseButton.Left);
    }

    private sealed class ExportPicker : IWorkspacePathPicker
    {
        public Queue<Task<string?>> Replies { get; } = new();
        public List<string> Suggestions { get; } = [];
        public Task<string?> PickFolderAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickFileAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickSavePathAsync(Window owner, string suggestedName) => Task.FromResult<string?>(null);
        public Task<string?> PickResultsExportPathAsync(Window owner, string suggestedName)
        {
            Suggestions.Add(suggestedName);
            return Replies.Dequeue();
        }
    }

    private sealed class ExportFolder : IDisposable
    {
        public DirectoryInfo Root { get; } = Directory.CreateTempSubdirectory("psa-results-export-");
        public string PathFor(string name) => Path.Combine(Root.FullName, name);
        public void Dispose() => Root.Delete(recursive: true);
    }
}
