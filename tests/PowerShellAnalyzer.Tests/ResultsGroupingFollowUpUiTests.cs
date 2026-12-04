using System.Management.Automation;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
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
    private const string MixedTypeProperty = """
        [pscustomobject]@{ Type='Int32'; Name='Backup failed' }
        [pscustomobject]@{ Type='Info'; Name='Backup completed' }
        [int]42
        """;

    [AvaloniaTheory]
    [InlineData("ResultGroupingComboBox", null, "out", "Output class")]
    [InlineData("ResultGroupingComboBox", null, "prop", "Property: Output class")]
    [InlineData("ResultSortComboBox", null, "out", "Output class")]
    [InlineData("ResultSortComboBox", null, "ty", "Type")]
    [InlineData("ResultThenGroupByComboBox", "ResultGroupKeysButton", "out", "Output class")]
    [InlineData("ResultThenGroupByComboBox", "ResultGroupKeysButton", "prop", "Property: Output class")]
    [InlineData("ResultThenByComboBox", "ResultSortKeysButton", "out", "Output class")]
    [InlineData("ResultThenByComboBox", "ResultSortKeysButton", "prop", "Property: Output class")]
    public async Task ResultSelectorsTypeSearchByDisplayedLabel(string pickerName, string? keysButtonName, string prefix, string label)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var ui = new Surface(shell);
        await ui.RunAsync("[pscustomobject]@{ Name='Backup'; Type='Critical'; 'Output class'='user field' }", 1);
        ui.Runspace.SelectedResultGrouping = "Name";
        ui.Runspace.SelectedResultSortColumn = "Name";
        Assert.Equal(new Size(700, 560), ui.Window.ClientSize);

        var container = (Control)ui.View;
        if (keysButtonName is not null)
        {
            var button = ui.View.FindControl<Button>(keysButtonName)!;
            Assert.True(button.Focus());
            ui.Press(Key.Space, PhysicalKey.Space);
            var flyout = Assert.IsType<Flyout>(button.Flyout);
            await UiTestHost.WaitForAsync(() => flyout.IsOpen && ((Control)flyout.Content!).IsKeyboardFocusWithin);
            container = (Control)flyout.Content!;
        }

        var picker = UiTestHost.FindRequiredDescendant<ComboBox>(container, pickerName);
        var expectedKey = label switch
        {
            "Type" => ResultTableColumn.PropertyKey("Type"),
            "Output class" when pickerName.Contains("Group", StringComparison.Ordinal) => RunspaceTabViewModel.TypeResultGrouping,
            "Output class" => ResultTableColumn.OutputClassKey,
            _ => ResultTableColumn.PropertyKey("Output class")
        };
        Assert.Contains(expectedKey, picker.Items);
        Assert.True(picker.Focus());
        Assert.NotEqual(expectedKey, picker.SelectedItem);
        ui.Window.KeyTextInput(prefix);
        Assert.Equal(expectedKey, picker.SelectedItem);
        Assert.True(picker.IsFocused);
    }

    [AvaloniaFact]
    public async Task SameShortNameOutputClassesSortByQualifiedTypeInBothDirections()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var ui = new Surface(shell);
        await ui.RunAsync("""
            $timers = [System.Timers.Timer]::new()
            $threading = [System.Threading.Timer]::new([System.Threading.TimerCallback]{}, $null, -1, -1)
            try { $timers; $threading; $timers } finally { $timers.Dispose(); $threading.Dispose() }
            """, 3);

        Assert.Equal(new[] { "Timer (System.Threading.Timer)", "Timer (System.Timers.Timer)" },
            ui.Source.Items.Select(group => group.GroupKey));
        Assert.Equal(new[] { 1, 0, 2 }, ui.Runspace.VisibleResultRows.Select(row => row.OutputIndex));

        var direction = ui.View.FindControl<ToggleButton>("ResultSortDirectionToggle")!;
        Assert.True(direction.Focus());
        ui.Press(Key.Space, PhysicalKey.Space);
        Assert.True(ui.Runspace.IsResultSortDescending);
        Assert.Equal(new[] { "Timer (System.Timers.Timer)", "Timer (System.Threading.Timer)" },
            ui.Source.Items.Select(group => group.GroupKey));
        Assert.Equal(new[] { 0, 2, 1 }, ui.Runspace.VisibleResultRows.Select(row => row.OutputIndex));
    }

    [AvaloniaFact]
    public async Task OutputClassAndTypePropertyAreIndependentInCompactResults()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var ui = new Surface(shell);
        await ui.RunAsync(MixedTypeProperty, 3);

        Assert.Equal(new Size(700, 560), ui.Window.ClientSize);
        var groups = ui.Source.Items.ToArray();
        Assert.Equal(new[] { "Int32", "PSCustomObject" }, groups.Select(group => group.GroupKey));
        Assert.Equal(2, Assert.Single(groups[0].Children).Row!.OutputIndex);
        Assert.Equal(new[] { 0, 1 }, groups[1].Children.Select(leaf => leaf.Row!.OutputIndex));

        await UiTestHost.WaitForAsync(() => ui.Row(groups[1])?.TryGetCell(0) is { Bounds.Height: > 0 });
        ui.Click(ui.Row(groups[1])!.TryGetCell(0)!);
        var failed = groups[1].Children[0];
        ui.Press(Key.Right, PhysicalKey.ArrowRight);
        ui.Press(Key.Right, PhysicalKey.ArrowRight);
        var originalRow = failed.Row!;
        Assert.Equal(originalRow.OutputIndex, ui.Runspace.SelectedResultRow?.OutputIndex);
        Assert.Same(originalRow, ui.Runspace.SelectedResultRow);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(ui.Runspace.SelectedInspectorTarget?.RawValue, originalRow.Source));
        var inspector = ui.Runspace.SelectedInspectorTarget;
        ui.Press(Key.C, PhysicalKey.C, RawInputModifiers.Control);
        Assert.Equal("PSCustomObject\tInt32\tBackup failed\t", await ui.Window.Clipboard!.TryGetTextAsync());
        Assert.Equal("Output class", ui.Source.Columns[0].Header);
        Assert.Equal("Type", ui.Source.Columns[1].Header);
        var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(
            UiTestHost.FindRequiredDescendant<ScrollViewer>(ui.Grid, "PART_ScrollViewer"), "PART_ContentPresenter");
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        var leafCell = ui.Row(failed)!.TryGetCell(1)!;
        var leafPoint = leafCell.TranslatePoint(default, viewport)!.Value;
        Assert.InRange(leafPoint.Y, 0, viewport.Bounds.Height - leafCell.Bounds.Height + 1);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(ui.Window, "results-output-class-700.png", shell.ContentRoot)));

        var groupPicker = ui.View.FindControl<ComboBox>("ResultGroupingComboBox")!;
        ui.Click(groupPicker);
        await UiTestHost.WaitForAsync(() => groupPicker.IsDropDownOpen &&
            groupPicker.ContainerFromIndex(2) is { Bounds.Height: > 0 });
        var classOption = Assert.IsType<ComboBoxItem>(groupPicker.ContainerFromIndex(1));
        var propertyOption = Assert.IsType<ComboBoxItem>(groupPicker.ContainerFromIndex(2));
        Assert.Contains(classOption.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Output class");
        Assert.Contains(propertyOption.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Type");
        Assert.Equal("Output class", ControlAutomationPeer.CreatePeerForElement(classOption)!.GetName());
        Assert.Equal("Type", ControlAutomationPeer.CreatePeerForElement(propertyOption)!.GetName());
        ui.Click(propertyOption);
        var propertyKey = ResultTableColumn.PropertyKey("Type");
        Assert.Equal(propertyKey, ui.Runspace.SelectedResultGrouping);
        Assert.Equal(new[] { "Info", "Int32", "(blank)" }, ui.Source.Items.Select(group => group.GroupKey));
        Assert.Same(originalRow, ui.Runspace.SelectedResultRow);
        Assert.Same(inspector, ui.Runspace.SelectedInspectorTarget);

        ui.Runspace.SelectedResultGrouping = RunspaceTabViewModel.TypeResultGrouping;
        var groupKeys = ui.View.FindControl<Button>("ResultGroupKeysButton")!;
        ui.Click(groupKeys);
        var groupContent = (Control)((Flyout)groupKeys.Flyout!).Content!;
        var thenGroupBy = UiTestHost.FindRequiredDescendant<ComboBox>(groupContent, "ResultThenGroupByComboBox");
        var keyList = UiTestHost.FindRequiredDescendant<ListBox>(groupContent, "ResultGroupKeyList");
        await UiTestHost.WaitForAsync(() => keyList.IsKeyboardFocusWithin);
        Assert.True(thenGroupBy.Focus());
        ui.Press(Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(propertyKey, thenGroupBy.SelectedItem);
        ui.Press(Key.Tab, PhysicalKey.Tab);
        Assert.True(UiTestHost.FindRequiredDescendant<Button>(groupContent, "ResultGroupKeyAdd").IsFocused);
        ui.Press(Key.Space, PhysicalKey.Space);
        Assert.Equal(new[] { "1. Output class", "2. Type" }, keyList.Items.Cast<string>());
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(ui.Window, "results-output-class-keys-700.png", shell.ContentRoot)));
        ui.Press(Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(ui.Grid.Source, ui.Source) &&
            groupKeys.Flyout?.IsOpen == false &&
            ui.Grid.GetVisualDescendants().OfType<TreeDataGridColumnHeader>().Any(header => Equals(header.Header, "Type")));
        var propertyHeader = ui.Grid.GetVisualDescendants().OfType<TreeDataGridColumnHeader>()
            .Single(header => Equals(header.Header, "Type"));
        ui.Click(propertyHeader, modifiers: RawInputModifiers.Shift);
        Assert.Equal(new ResultSortCriterion[] { new(ResultTableColumn.OutputClassKey), new(propertyKey) },
            ui.Runspace.ActiveResultSort);
        Assert.Equal(new[] { "Info", "Int32" }, ui.Source.Items.Single(group => group.GroupKey == "PSCustomObject")
            .Children.Select(group => group.GroupKey));
        Assert.Same(originalRow, ui.Runspace.SelectedResultRow);
        Assert.Same(inspector, ui.Runspace.SelectedInspectorTarget);

        await ui.RunAsync("[pscustomobject]@{ Name='No custom type' }; [int]42", 2);
        Assert.Equal(RunspaceTabViewModel.TypeResultGrouping, Assert.Single(ui.Runspace.ActiveResultGroupKeys));
        Assert.Equal(new ResultSortCriterion(ResultTableColumn.OutputClassKey), Assert.Single(ui.Runspace.ActiveResultSort));
        Assert.Null(ui.Runspace.SelectedResultRow);
        await ui.RunAsync(MixedTypeProperty, 3);
        Assert.Equal(new[] { RunspaceTabViewModel.TypeResultGrouping, propertyKey }, ui.Runspace.ActiveResultGroupKeys);
        Assert.Equal(new ResultSortCriterion[] { new(ResultTableColumn.OutputClassKey), new(propertyKey) },
            ui.Runspace.ActiveResultSort);
        Assert.Null(ui.Runspace.SelectedResultRow);
    }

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
        Assert.True(ui.Row(parent)!.TryGetCell(0)!.Focus());
        ui.Press(Key.Enter, PhysicalKey.Enter);
        Assert.DoesNotContain(ui.Source.Rows, row => ReferenceEquals(row.Model, ready));

        var first = ui.Source;
        var typeHeader = ui.Grid.GetVisualDescendants().OfType<TreeDataGridColumnHeader>()
            .Single(header => Equals(header.Header, "Output class"));
        ui.Click(typeHeader, MouseButton.Right);
        await UiTestHost.WaitForAsync(() => ui.Grid.ContextMenu?.IsOpen == true);
        var menu = ui.Grid.ContextMenu!;
        var visibility = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Column Visibility"));
        await UiTestHost.WaitForAsync(() => visibility.IsEffectivelyVisible && visibility.Bounds.Height > 0);
        ClickPopupItem(visibility);
        var team = Assert.Single(visibility.Items.OfType<MenuItem>(), item => AutomationProperties.GetName(item) == "Team");
        await UiTestHost.WaitForAsync(() => team.IsEffectivelyVisible && team.Bounds.Height > 0);
        ClickPopupItem(team);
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

        static void ClickPopupItem(MenuItem item)
        {
            var root = TopLevel.GetTopLevel(item)!;
            var point = item.TranslatePoint(new Rect(item.Bounds.Size).Center, root)!.Value;
            root.MouseDown(point, MouseButton.Left);
            root.MouseUp(point, MouseButton.Left);
        }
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

        public void Click(Control control, MouseButton button = MouseButton.Left, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            var point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, Window)!.Value;
            Window.MouseDown(point, button, modifiers);
            Window.MouseUp(point, button, modifiers);
        }

        public void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            Window.KeyPress(key, modifiers, physical, null);
            Window.KeyRelease(key, modifiers, physical, null);
        }
    }
}
