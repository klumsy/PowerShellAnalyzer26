using System.Management.Automation;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsGroupingFollowUpUiTests
{
    private const string Teams = """
        [pscustomobject]@{ Team='A'; State='Hold'; Score=9 }
        [pscustomobject]@{ Team='A'; State='Ready'; Score=3 }
        [pscustomobject]@{ Team='A'; State='Ready'; Score=20 }
        [pscustomobject]@{ Team='B'; State='Ready'; Score=2 }
        """;

    [AvaloniaFact]
    public async Task DeferredBucketStaysDistinctFromBlankAndLiteralWithoutRunningGetter()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var ui = new Surface(shell);
        await ui.RunAsync("""
            Update-TypeData -TypeName PSA.GroupingWitness -DefaultDisplayPropertySet Name -Force
            [pscustomobject]@{ PSTypeName='PSA.GroupingWitness'; Name='Blank'; Metric=$null }
            $probe = [pscustomobject]@{ PSTypeName='PSA.GroupingWitness'; Name='Deferred'; Reads=0 }
            $probe | Add-Member ScriptProperty Metric { $this.Reads++; 7 }
            $probe
            [pscustomobject]@{ PSTypeName='PSA.GroupingWitness'; Name='Literal'; Metric='(deferred)' }
            """, 3);
        ui.Runspace.SelectedResultGrouping = "Metric";
        var groups = ui.Source.Items.ToArray();
        Assert.Equal(3, groups.Length);
        Assert.Equal(new[] { "\"(deferred)\"", "(blank)", "(deferred)" }, groups.Select(group => group.GroupKey));
        Assert.Equal(new[] { 2, 0, 1 }, groups.Select(group => Assert.Single(group.Children).Row!.OutputIndex));
        Assert.Equal(0, PSObject.AsPSObject(ui.Runspace.ResultRows[1]!).Properties["Reads"].Value);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(ui.Window, "results-grouping-deferred-700.png", shell.ContentRoot)));
    }

    [AvaloniaFact]
    public async Task AdjacentNumericAndTextValuesWithTheSameCaptionFormDistinctGroups()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var ui = new Surface(shell);
        await ui.RunAsync("""
            [pscustomobject]@{ Metric=1; Label='number' }
            [pscustomobject]@{ Metric='1'; Label='text' }
            [pscustomobject]@{ Metric=[long]1; Label='same number' }
            """, 3);
        ui.Runspace.SelectedResultGrouping = "Metric";
        var groups = ui.Source.Items.ToArray();
        Assert.Equal(2, groups.Length);
        Assert.Equal(new[] { "1 (number)", "1 (text)" }, groups.Select(group => group.GroupKey));
        Assert.Equal(new[] { 0, 2 }, groups[0].Children.Select(leaf => leaf.Row!.OutputIndex));
        Assert.Equal(1, Assert.Single(groups[1].Children).Row!.OutputIndex);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(ui.Window, "results-grouping-typed-700.png", shell.ContentRoot)));
    }

    [AvaloniaFact]
    public async Task ColumnPickerKeepsHiddenChildExpansionAndDoesNotOpenItsParent()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var ui = new Surface(shell);
        await ui.RunAsync(Teams, 4);
        ui.Runspace.SetResultGroupingKeys(["Team", "State"]);
        var parent = ui.Source.Items.First();
        await UiTestHost.WaitForAsync(() => ui.Row(parent) is { Bounds.Height: > 0 });
        ui.Click(ui.Row(parent)!.TryGetCell(0)!);
        ui.Press(Key.Enter, PhysicalKey.Enter);
        var ready = parent.Children[1];
        await UiTestHost.WaitForAsync(() => ui.Row(ready)?.TryGetCell(0) is { Bounds.Height: > 0 });
        Assert.True(ui.Row(ready)!.TryGetCell(0)!.Focus());
        ui.Press(Key.Enter, PhysicalKey.Enter);
        Assert.Contains(ui.Source.Rows, row => ReferenceEquals(row.Model, ready.Children[0]));
        ui.Click(ui.Row(parent)!.TryGetCell(0)!);
        ui.Press(Key.Enter, PhysicalKey.Enter);
        Assert.DoesNotContain(ui.Source.Rows, row => ReferenceEquals(row.Model, ready));

        var first = ui.Source;
        var typeHeader = ui.Grid.GetVisualDescendants().OfType<TreeDataGridColumnHeader>().Single(header => Equals(header.Header, "Type"));
        ui.Click(typeHeader, MouseButton.Right);
        await UiTestHost.WaitForAsync(() => ui.Grid.ContextMenu?.IsOpen == true);
        var menu = ui.Grid.ContextMenu!;
        var team = Assert.Single(menu.Items.OfType<MenuItem>(), item => AutomationProperties.GetName(item) == "Team");
        await UiTestHost.WaitForAsync(() => team.IsEffectivelyVisible && team.Bounds.Height > 0);
        ui.Click(team);
        await UiTestHost.WaitForAsync(() => !ReferenceEquals(first, ui.Source) && ui.Grid.Source!.Columns.All(column => !Equals(column.Header, "Team")));
        menu.Close();
        parent = ui.Source.Items.First();
        ready = parent.Children[1];
        var untouched = parent.Children[0];
        Assert.DoesNotContain(ui.Source.Rows, row => ReferenceEquals(row.Model, ready));
        await UiTestHost.WaitForAsync(() => ui.Row(parent)?.TryGetCell(0) is { Bounds.Height: > 0 });
        ui.Click(ui.Row(parent)!.TryGetCell(0)!);
        ui.Press(Key.Enter, PhysicalKey.Enter);
        Assert.Contains(ui.Source.Rows, row => ReferenceEquals(row.Model, ready.Children[0]));
        Assert.DoesNotContain(ui.Source.Rows, row => ReferenceEquals(row.Model, untouched.Children[0]));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(ui.Window, "results-grouping-expansion-restored-700.png", shell.ContentRoot)));
    }

    [AvaloniaFact]
    public async Task PendingGroupListFocusDoesNotReclaimThenGroupBy()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var ui = new Surface(shell);
        await ui.RunAsync(Teams, 4);
        ui.Runspace.SetResultGroupingKeys(["Team", "State"]);
        var keys = ui.View.FindControl<Button>("ResultGroupKeysButton")!;
        ui.Click(keys);
        var content = Assert.IsType<StackPanel>(Assert.IsType<Flyout>(keys.Flyout).Content);
        var keyList = UiTestHost.FindRequiredDescendant<ListBox>(content, "ResultGroupKeyList");
        var thenBy = UiTestHost.FindRequiredDescendant<ComboBox>(content, "ResultThenGroupByComboBox");
        var up = UiTestHost.FindRequiredDescendant<Button>(content, "ResultGroupKeyUp");
        await UiTestHost.WaitForAsync(() => keyList.IsKeyboardFocusWithin);
        ui.Press(Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(1, keyList.SelectedIndex);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            Assert.True(up.Focus(NavigationMethod.Tab));
            // Route the click without Headless input pumping between the mutation and the newer focus.
            up.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("State", ui.Runspace.SelectedResultGrouping);
            Assert.True(thenBy.Focus(NavigationMethod.Tab));
        });
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.True(thenBy.IsFocused);
        ui.Press(Key.Down, PhysicalKey.ArrowDown);
        Assert.IsType<string>(thenBy.SelectedItem);
        Assert.True(keys.Flyout!.IsOpen);
        Assert.Equal(new[] { "State", "Team" }, ui.Runspace.AuthoredResultGroupKeys);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(ui.Window, "results-grouping-then-by-focus-700.png", shell.ContentRoot)));
    }

    private sealed class Surface
    {
        private readonly MainWindowViewModel _vm;
        public Surface(UiShellHandle shell)
        {
            _vm = shell.ViewModel;
            Window = shell.Window;
            Window.Width = Window.MinWidth;
            Window.Height = Window.MinHeight;
            Runspace = _vm.SelectedRunspace!;
            View = Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
            Grid = View.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        }

        public MainWindow Window { get; }
        public RunspaceWorkspaceView View { get; }
        public TreeDataGrid Grid { get; }
        public RunspaceTabViewModel Runspace { get; }
        public HierarchicalTreeDataGridSource<ResultTreeNodeViewModel> Source => Runspace.GroupedResultsTreeSource!;

        public async Task RunAsync(string script, int count)
        {
            Runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
            Runspace.CommandText = script;
            await _vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !Runspace.IsBusy && Runspace.VisibleResultRows.Count == count && Grid.IsEffectivelyVisible);
        }

        public TreeDataGridRow? Row(ResultTreeNodeViewModel model) => Grid.GetVisualDescendants().OfType<TreeDataGridRow>()
            .FirstOrDefault(row => row.IsEffectivelyVisible && ReferenceEquals(row.Model, model));

        public void Click(Control control, MouseButton button = MouseButton.Left)
        {
            var point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, Window)!.Value;
            Window.MouseDown(point, button);
            Window.MouseUp(point, button);
        }

        public void Press(Key key, PhysicalKey physical)
        {
            Window.KeyPress(key, RawInputModifiers.None, physical, null);
            Window.KeyRelease(key, RawInputModifiers.None, physical, null);
        }
    }
}
