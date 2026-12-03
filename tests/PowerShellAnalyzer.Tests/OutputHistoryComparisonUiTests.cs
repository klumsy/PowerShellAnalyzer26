using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class OutputHistoryComparisonUiTests
{
    [AvaloniaFact]
    public async Task CompareNativeOutputByKeyAcrossReorderingWithoutReplacingLiveResults()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var first = Assert.Single(vm.Runspaces);
        await Submit(vm, """
            [pscustomobject]@{ Id = 'Ridge'; Reading = 42; State = 'Ready' }
            [pscustomobject]@{ Id = 'Harbor'; Reading = 18; State = 'Ready' }
            [pscustomobject]@{ Id = 'Dunes'; Reading = 7; State = 'Standby' }
            """);
        await Submit(vm, """
            [pscustomobject]@{ Id = 'Harbor'; Reading = 18; State = 'Ready' }
            [pscustomobject]@{ Id = 'Ridge'; Reading = 46; State = 'Ready' }
            [pscustomobject]@{ Id = 'Orchard'; Reading = 24; State = 'New' }
            """);
        var originalRows = first.ResultRows.ToArray();
        var originalTree = first.GroupedResultsTreeSource;
        var originalTranscript = first.ConsoleTranscript;
        first.CommandText = "unfinished pipeline";
        var originalExecution = first.LatestExecutionRequestId;
        var window = shell.Window;
        window.FindControl<MenuItem>("OutputHistoryMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var history = Assert.Single(window.OwnedWindows.OfType<OutputHistoryWindow>());
        var compareButton = history.FindControl<Button>("OutputHistoryCompare")!;
        Click(history, compareButton);
        var dialog = Assert.Single(history.OwnedWindows.OfType<OutputHistoryComparisonWindow>());
        var view = Assert.IsType<OutputHistoryComparisonViewModel>(dialog.DataContext);
        var picker = dialog.FindControl<ComboBox>("CompareMatchPicker")!;
        await UiTestHost.WaitForAsync(() => picker.IsEnabled && view.Rows.Count == 3);
        Assert.Equal(1, view.Baseline!.Run!.Number);
        Assert.Equal(2, view.Current!.Run!.Number);
        Assert.All(view.Rows, row => Assert.True(row.IsChanged));

        picker.SelectedItem = Assert.Single(view.MatchChoices, item => item.PropertyName == "Id");
        await UiTestHost.WaitForAsync(() => view.Rows.Any(row => row.IsAdded));
        var ridge = Assert.Single(view.Rows, row => row.IsChanged);
        Assert.Equal(("Ridge  [String]", "#1", "#2"), (ridge.Identity, ridge.BeforeRow, ridge.AfterRow));
        Assert.Equal(("42", "46"), ridge.Fields.Where(field => field.Name == "Reading")
            .Select(field => (field.BeforeText, field.AfterText)).Single());
        Assert.Equal("Orchard  [String]", Assert.Single(view.Rows, row => row.IsAdded).Identity);
        Assert.Equal("Dunes  [String]", Assert.Single(view.Rows, row => row.IsRemoved).Identity);
        Assert.DoesNotContain(view.Rows, row => row.Identity == "Harbor  [String]");
        Click(dialog, dialog.FindControl<CheckBox>("CompareShowSame")!);
        await UiTestHost.WaitForAsync(() => view.Rows.Any(row => row.Difference == CapturedOutputComparison.Status.SameCaptured));
        Assert.Equal("Harbor  [String]", Assert.Single(view.Rows, row => row.State == "Same captured").Identity);
        var grid = dialog.FindControl<DataGrid>("CompareRows")!;
        grid.SelectedItem = ridge;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(view.SelectedRow, ridge) && dialog.FindControl<DataGrid>("CompareFields")!.IsReadOnly);
        dialog.Width = dialog.MinWidth;
        await UiTestHost.WaitForAsync(() => dialog.ClientSize.Width == dialog.MinWidth);
        await UiTestHost.CaptureAsync(dialog, "output-history-keyed-comparison.png", shell.ContentRoot);
        Click(dialog, dialog.FindControl<Button>("CompareSwap")!);
        await UiTestHost.WaitForAsync(() => view.Rows.Any(row => row.IsRemoved && row.Identity == "Orchard  [String]"));
        Assert.Equal((2L, 1L), (view.Baseline!.Run!.Number, view.Current!.Run!.Number));
        Assert.Equal("Dunes  [String]", Assert.Single(view.Rows, row => row.IsAdded).Identity);

        Assert.Equal(originalRows, first.ResultRows.ToArray());
        Assert.Same(originalTree, first.GroupedResultsTreeSource);
        Assert.Equal(originalTranscript, first.ConsoleTranscript);
        Assert.Equal(originalExecution, first.LatestExecutionRequestId);
        Assert.Equal("unfinished pipeline", first.CommandText);
        dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && history.IsVisible);

        Click(history, compareButton);
        var reopened = Assert.Single(history.OwnedWindows.OfType<OutputHistoryComparisonWindow>());
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !history.IsVisible && !reopened.IsVisible);
        Assert.NotSame(first, vm.SelectedRunspace);
    }

    private static async Task Submit(MainWindowViewModel vm, string command)
    {
        var runspace = vm.SelectedRunspace!;
        runspace.CommandText = command;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.CommandText.Length == 0);
    }

    private static void Click(Window window, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }
}
