using System.Management.Automation;
using Avalonia.Threading;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed partial class ResultsExplorerRowActionsUiTests
{
    private const string StoreRow = "Store Result in Variable...";
    private const string StoreGroup = "Store Group in Variable...";

    [AvaloniaFact]
    public async Task StoreResultRejectsAnExistingNameAndPreservesTheCommandDraft()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        window.Width = 770;
        window.Height = 650;
        var runspace = vm.SelectedRunspace!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = """
            $alreadyHere = 'do not overwrite'
            $relay = [pscustomobject]@{ Station = 'North relay'; Signal = 38 }
            $relay
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 1);
        var native = Assert.IsType<PowerShellSession>(runspace.Session).NativeRunspace;
        var grid = UiTestHost.FindRequiredDescendant<TreeDataGrid>(window, "ResultsTreeGrid");
        var source = runspace.GroupedResultsTreeSource!;
        source.Expand(0);
        var leaf = await FindRowAsync(grid, model => model is ResultTreeNodeViewModel { Row: not null });
        runspace.CommandText = "$unfinished |";
        var transcript = runspace.TranscriptBlocks.ToArray();

        var dialog = await OpenStoreResultAsync(window, leaf, StoreRow);
        var input = dialog.FindControl<TextBox>("VariableInput")!;
        var button = dialog.FindControl<Button>("StoreResultButton")!;
        await UiTestHost.WaitForAsync(() => input.IsFocused);
        input.Text = "$script:bad";
        await UiTestHost.WaitForAsync(() => !button.IsEnabled);
        input.Text = "AlreadyHere";
        await UiTestHost.WaitForAsync(() => button.IsEnabled && button.Bounds.Width > 0);
        Click(dialog, button);
        await UiTestHost.WaitForAsync(() => dialog.FindControl<TextBlock>("VariableFeedback")!.Text?.Contains("already exists", StringComparison.Ordinal) == true);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "result-variable-name-conflict.png", shell.ContentRoot)));
        Assert.Equal("do not overwrite", native.SessionStateProxy.PSVariable.GetValue("alreadyHere"));

        input.Text = "$north";
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        Click(dialog, button);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.StatusText.Contains("$north", StringComparison.Ordinal));
        var stored = PSObject.AsPSObject(native.SessionStateProxy.PSVariable.GetValue("north"));
        Assert.Equal("North relay", stored.Members["Station"].Value);
        Assert.Equal(38, stored.Members["Signal"].Value);
        Assert.Equal("$unfinished |", runspace.CommandText);
        Assert.Equal(transcript, runspace.TranscriptBlocks.ToArray());
        Assert.Same(source, runspace.GroupedResultsTreeSource);

        runspace.CommandText = "$north.Signal = 50; $relay.Signal";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        Assert.Equal(50, PSObject.AsPSObject(native.SessionStateProxy.PSVariable.GetValue("relay")).Members["Signal"].Value);
    }

    [AvaloniaFact]
    public async Task StoreCollapsedGroupUsesTheFilteredSortOrderAndSeedsOnlyAnEmptyCommandBar()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        window.Width = 860;
        window.Height = 650;
        var runspace = vm.SelectedRunspace!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = """
            [pscustomobject]@{ Team = 'Harbor'; Signal = 25; Status = 'Ready' }
            [pscustomobject]@{ Team = 'Harbor'; Signal = 92; Status = 'Offline' }
            [pscustomobject]@{ Team = 'Harbor'; Signal = 11; Status = 'Ready' }
            [pscustomobject]@{ Team = 'North'; Signal = 80; Status = 'Ready' }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => vm.CanFilterGroupedResults(runspace));
        runspace.SetResultGroupingKeys(["Team"]);
        runspace.SelectedResultSortColumn = "Signal";
        runspace.IsResultSortDescending = false;
        Assert.True(await vm.SetGroupedResultFilterAsync(runspace, "Harbor Ready", () => true, TestContext.Current.CancellationToken));
        var group = Assert.Single(runspace.GroupedResultsTreeSource!.Items);
        Assert.False(group.IsGroupExpanded);
        runspace.CommandText = string.Empty;
        var grid = UiTestHost.FindRequiredDescendant<TreeDataGrid>(window, "ResultsTreeGrid");
        var row = await FindRowAsync(grid, model => ReferenceEquals(model, group));
        var dialog = await OpenStoreResultAsync(window, row, StoreGroup);
        var input = dialog.FindControl<TextBox>("VariableInput")!;
        var store = dialog.FindControl<Button>("StoreResultButton")!;
        await UiTestHost.WaitForAsync(() => store.Bounds.Width > 0);
        Assert.Equal("$results", input.Text);
        Assert.Contains("2 results", dialog.FindControl<TextBlock>("ResultSummary")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "result-group-store-variable.png", shell.ContentRoot)));
        Click(dialog, store);
        var console = UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox");
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && console.Text == "$results" && console.IsFocused);
        Assert.False(group.IsGroupExpanded);
        var session = Assert.IsType<PowerShellSession>(runspace.Session);
        var stored = Assert.IsType<object[]>(session.NativeRunspace.SessionStateProxy.PSVariable.GetValue("results"));
        Assert.Equal([11, 25], stored.Select(value => Assert.IsType<int>(PSObject.AsPSObject(value).Members["Signal"].Value)));
    }

    [AvaloniaFact]
    public async Task StoreResultDialogIsRetiredBySwitchingAwayAndBack()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        var runspace = vm.SelectedRunspace!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = "[pscustomobject]@{ Station = 'West'; Signal = 9 }";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 1);
        runspace.GroupedResultsTreeSource!.Expand(0);
        var grid = UiTestHost.FindRequiredDescendant<TreeDataGrid>(window, "ResultsTreeGrid");
        var leaf = await FindRowAsync(grid, model => model is ResultTreeNodeViewModel { Row: not null });
        var dialog = await OpenStoreResultAsync(window, leaf, StoreRow);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var other = vm.SelectedRunspace!;
        Assert.NotSame(runspace, other);
        vm.SelectedRunspace = runspace;
        var store = dialog.FindControl<Button>("StoreResultButton")!;
        Click(dialog, store);
        await UiTestHost.WaitForAsync(() => dialog.FindControl<TextBlock>("VariableFeedback")!.Text?.Contains("changed", StringComparison.Ordinal) == true);
        Assert.Null(Assert.IsType<PowerShellSession>(runspace.Session).NativeRunspace.SessionStateProxy.PSVariable.Get("result"));
        Assert.Null(Assert.IsType<PowerShellSession>(other.Session).NativeRunspace.SessionStateProxy.PSVariable.Get("result"));
        dialog.Close();
    }

    [AvaloniaFact]
    public async Task StoreResultFromHierarchyRetainsTheSelectedNestedCollection()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        var runspace = vm.SelectedRunspace!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = "$report = [pscustomobject]@{ Payload = @{ Signals = [int[]](4, 8, 13) } }; $report";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 1);
        runspace.IsHierarchicalResultsMode = true;
        runspace.HierarchicalResultsTreeSource!.Expand(0);
        var grid = UiTestHost.FindRequiredDescendant<TreeDataGrid>(window, "HierarchicalResultsTreeGrid");
        var payload = await FindRowAsync(grid, model => model is HierarchicalResultNodeViewModel { Name: "Payload", RawValue: not null });
        var dialog = await OpenStoreResultAsync(window, payload, StoreRow);
        var input = dialog.FindControl<TextBox>("VariableInput")!;
        var store = dialog.FindControl<Button>("StoreResultButton")!;
        input.Text = "$payload";
        await UiTestHost.WaitForAsync(() => store.IsEnabled && store.Bounds.Width > 0);
        Click(dialog, store);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.StatusText.Contains("$payload", StringComparison.Ordinal));
        var native = Assert.IsType<PowerShellSession>(runspace.Session).NativeRunspace;
        var stored = Assert.IsType<System.Collections.Hashtable>(
            PSObject.AsPSObject(native.SessionStateProxy.PSVariable.GetValue("payload")).BaseObject);
        Assert.Equal([4, 8, 13], Assert.IsType<int[]>(stored["Signals"]));
        var report = PSObject.AsPSObject(native.SessionStateProxy.PSVariable.GetValue("report"));
        Assert.Same(stored, PSObject.AsPSObject(report.Members["Payload"].Value).BaseObject);
    }

    private static async Task<ResultVariableWindow> OpenStoreResultAsync(Window window, TreeDataGridRow row, string action)
    {
        await UiTestHost.WaitForAsync(() => row.TryGetCell(0) is { Bounds.Width: > 0 });
        Click(window, row.TryGetCell(0)!, MouseButton.Right);
        await ClickMenuItemAsync(row, action);
        return Assert.Single(window.OwnedWindows.OfType<ResultVariableWindow>());
    }
}
