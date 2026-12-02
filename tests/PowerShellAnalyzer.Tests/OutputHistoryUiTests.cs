using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class OutputHistoryUiTests
{
    [AvaloniaFact]
    public async Task BrowseAnEarlierObjectWithNativeKeyboardNavigationAndPreserveTheCurrentRepl()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        var first = Assert.Single(vm.Runspaces);
        var menu = window.FindControl<MenuItem>("OutputHistoryMenuItem")!;
        Assert.False(menu.IsEnabled);
        await Submit(vm, "'Baseline: sample data'");
        await Submit(vm, "'Prior model'; [pscustomobject]@{ Site = 'North Ridge'; Signals = @(24, 27, 31); Healthy = $true }; 19");
        await Submit(vm, "[pscustomobject]@{ Site = 'North Harbor'; Healthy = $false }");
        var lastResults = first.ResultRows.ToArray();
        var transcript = first.TranscriptBlocks.ToArray();
        var revision = first.LatestExecutionRequestId;
        first.CommandText = "This draft is not submitted";
        Assert.True(menu.IsEnabled);
        menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<OutputHistoryWindow>().Any());
        var dialog = Assert.Single(window.OwnedWindows.OfType<OutputHistoryWindow>());
        var view = Assert.IsType<OutputHistoryViewModel>(dialog.DataContext);
        var list = dialog.FindControl<ListBox>("RecordedRunList")!;
        var grid = dialog.FindControl<DataGrid>("RecordedObjects")!;
        var tree = dialog.FindControl<TreeView>("RecordedMembers")!;
        var value = dialog.FindControl<TextBox>("RecordedValue")!;
        Assert.True(grid.IsReadOnly && value.IsReadOnly);
        await UiTestHost.WaitForAsync(() => list.IsKeyboardFocusWithin);
        dialog.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        await UiTestHost.WaitForAsync(() => view.SelectedRun is { Number: 2 } && view.SelectedObject is { Number: 1 });
        Assert.Equal(new[] { "Site", "Signals", "Healthy" }, view.SelectedRun!.Capture.Objects[1].Members.Select(member => member.Name));
        Assert.Equal(3, grid.ItemsSource.Cast<object>().Count());
        grid.SelectedIndex = 1;
        Assert.Same(view.SelectedRun.Capture.Objects[1], grid.SelectedItem);
        Assert.Same(grid.SelectedItem, view.SelectedObject);
        var signal = Assert.Single(view.SelectedObject!.Members, member => member.Name == "Signals");
        await UiTestHost.WaitForAsync(() => tree.GetVisualDescendants().OfType<TreeViewItem>().Any(item => ReferenceEquals(item.DataContext, signal)));
        var branch = Assert.Single(tree.GetVisualDescendants().OfType<TreeViewItem>(), item => ReferenceEquals(item.DataContext, signal));
        Assert.True(branch.Focus());
        dialog.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        await UiTestHost.WaitForAsync(() => branch.IsExpanded);
        tree.SelectedItem = signal.Children[1];
        await UiTestHost.WaitForAsync(() => value.Text?.EndsWith("\n27", StringComparison.Ordinal) == true);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "repl-structured-output-history.png", shell.ContentRoot)));
        Assert.Equal(first.Name, view.Runspace);
        Assert.Equal(revision, first.LatestExecutionRequestId);
        Assert.Equal(lastResults, first.ResultRows.ToArray());
        Assert.Equal(transcript, first.TranscriptBlocks.ToArray());
        Assert.Equal("This draft is not submitted", first.CommandText);

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var second = vm.SelectedRunspace!;
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && !menu.IsEnabled);
        await Submit(vm, "'Second runspace only'");
        Assert.Equal("Second runspace only", Assert.Single(second.CaptureOutputHistory()).Capture.Objects[0].Preview);
        vm.SelectedRunspace = first;
        await Submit(vm, "cls");
        Assert.False(menu.IsEnabled);
        Assert.Empty(first.CaptureOutputHistory());
        Assert.True(second.HasOutputHistory);
    }

    [AvaloniaFact]
    public async Task KeepsOnlyTheNewestRunsAndIncludesStoppedPartialOutput()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        for (var i = 1; i <= RunspaceTabViewModel.OutputHistoryCapacity + 1; i++) await Submit(vm, i.ToString());
        var recorded = runspace.CaptureOutputHistory();
        Assert.Equal(RunspaceTabViewModel.OutputHistoryCapacity, recorded.Length);
        Assert.Equal("2", recorded[^1].Capture.Objects[0].Preview);
        runspace.CommandText = "42; Start-Sleep -Seconds 30; 99";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsBusy && runspace.ResultRows.Contains(42));
        await vm.StopCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        var partial = runspace.CaptureOutputHistory()[0];
        Assert.True(partial.WasStopped);
        Assert.Equal("42", Assert.Single(partial.Capture.Objects).Preview);
    }

    private static async Task Submit(MainWindowViewModel vm, string command)
    {
        var runspace = vm.SelectedRunspace!;
        runspace.CommandText = command;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.CommandText.Length == 0);
    }
}
