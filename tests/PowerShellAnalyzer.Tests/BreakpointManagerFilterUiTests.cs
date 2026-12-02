using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class BreakpointManagerFilterUiTests
{
    [AvaloniaFact]
    public async Task HitSortIsNumericAndKeepsTheExactSelectedBreakpointOnRefresh()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        await RunAsync("""
            function Invoke-PsaSortLow {}
            function Invoke-PsaSortHigh {}
            function Invoke-PsaSortUnused {}
            $null = Set-PSBreakpoint -Command Invoke-PsaSortHigh -Action { $null = 0 }
            $null = Set-PSBreakpoint -Command Invoke-PsaSortLow -Action { $null = 0 }
            $null = Set-PSBreakpoint -Command Invoke-PsaSortUnused -Action { $null = 0 }
            1..2 | ForEach-Object { Invoke-PsaSortLow }
            1..10 | ForEach-Object { Invoke-PsaSortHigh }
            """);
        var low = Assert.Single(runspace.Breakpoints, row => row.Trigger == "Invoke-PsaSortLow");
        var high = Assert.Single(runspace.Breakpoints, row => row.Trigger == "Invoke-PsaSortHigh");
        var unused = Assert.Single(runspace.Breakpoints, row => row.Trigger == "Invoke-PsaSortUnused");
        Assert.Equal((2, 10, 0), (low.HitCount, high.HitCount, unused.HitCount));
        var manager = OpenManager(shell);
        manager.Width = manager.MinWidth;
        var grid = manager.FindControl<DataGrid>("BreakpointGrid")!;
        var filter = manager.FindControl<TextBox>("BreakpointFilterInput")!;
        var count = manager.FindControl<TextBlock>("BreakpointFilterCount")!;
        var toggle = manager.FindControl<Button>("ToggleBreakpointEnabledButton")!;
        await UiTestHost.WaitForAsync(() => count.Text == "3 breakpoints" && Header("Hits") is { Bounds.Width: > 0 });
        Assert.Null(grid.SelectedItem);
        Click(manager, Header("Hits"));
        await AssertOrderAsync(unused, low, high);
        Assert.Null(grid.SelectedItem);
        grid.SelectedItem = low;
        Click(manager, Header("Hits"));
        await AssertOrderAsync(high, low, unused);
        Assert.Same(low, grid.SelectedItem);

        TypeFilter(manager, filter, "Invoke-PsaSort");
        await AssertOrderAsync(high, low, unused);
        Assert.Equal("3 of 3 shown", count.Text);
        await RunAsync("1..12 | ForEach-Object { Invoke-PsaSortLow }");
        await AssertOrderAsync(low, high, unused);
        Assert.Equal(14, low.HitCount);
        Assert.Same(low, grid.SelectedItem);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(manager, "breakpoint-manager-hits-sort.png", shell.ContentRoot)));
        Click(manager, toggle);
        await UiTestHost.WaitForAsync(() => !low.Enabled);
        var snapshot = runspace.Session.GetBreakpointSnapshot();
        Assert.False(Assert.Single(snapshot, row => row.Id == low.Id).Enabled);
        Assert.True(Assert.Single(snapshot, row => row.Id == high.Id).Enabled);

        TypeFilter(manager, filter, "Invoke-PsaSort enabled");
        await AssertOrderAsync(high, unused);
        Assert.Null(grid.SelectedItem);
        Assert.False(toggle.IsEffectivelyEnabled);
        Press(manager, Key.Escape, PhysicalKey.Escape);
        await AssertOrderAsync(low, high, unused);
        Assert.True(filter.IsFocused);
        Assert.Null(grid.SelectedItem);
        Press(manager, Key.Down, PhysicalKey.ArrowDown);
        Assert.Same(low, grid.SelectedItem);
        Click(manager, Header("Trigger"));
        await AssertOrderAsync(high, low, unused);
        Assert.Same(low, grid.SelectedItem);

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var second = vm.SelectedRunspace!;
        var zulu = await AddNamedAsync(vm, second, BreakpointKind.Command, "Invoke-Zulu");
        var alpha = await AddNamedAsync(vm, second, BreakpointKind.Command, "Invoke-Alpha");
        await AssertOrderAsync(alpha, zulu);
        Assert.Null(grid.SelectedItem);
        vm.SelectedRunspace = runspace;
        await AssertOrderAsync(high, low, unused);
        Assert.Null(grid.SelectedItem);

        async Task RunAsync(string text)
        {
            runspace.CommandText = text;
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        }

        DataGridColumnHeader Header(string name) => Assert.Single(grid.GetVisualDescendants().OfType<DataGridColumnHeader>(),
            header => Equals(header.Content, name));

        Task AssertOrderAsync(params BreakpointViewModel[] expected) => UiTestHost.WaitForAsync(() =>
            grid.CollectionView.Cast<BreakpointViewModel>().SequenceEqual(expected));
    }

    [AvaloniaFact]
    public async Task KeyboardFilterFindsAStopRuleAndKeepsTheMinimumDialogUsable()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var source = TestPaths.GetFixturePath("debug-script.ps1");
        await vm.OpenDocumentFromPathAsync(source);
        var document = vm.SelectedDocument!;
        document.CaretLine = 6;
        await vm.ToggleBreakpointCommand.ExecuteAsync(null);
        var line = Assert.Single(runspace.Breakpoints);
        Assert.Null(await vm.ApplyBreakpointPolicyAsync(runspace, line, string.Empty, new(BreakpointHitMode.Exactly, 3)));
        await AddNamedAsync(vm, runspace, BreakpointKind.Command, "Get-Sensor");
        await AddNamedAsync(vm, runspace, BreakpointKind.Variable, "reading");

        var manager = OpenManager(shell);
        manager.Width = manager.MinWidth;
        manager.Height = manager.MinHeight;
        var grid = manager.FindControl<DataGrid>("BreakpointGrid")!;
        var filter = manager.FindControl<TextBox>("BreakpointFilterInput")!;
        var input = manager.FindControl<TextBox>("BreakpointTargetInput")!;
        var clear = manager.FindControl<Button>("ClearBreakpointFilterButton")!;
        var count = manager.FindControl<TextBlock>("BreakpointFilterCount")!;
        var empty = manager.FindControl<TextBlock>("BreakpointFilterEmptyState")!;
        var goTo = manager.FindControl<Button>("GoToBreakpointButton")!;
        var toggle = manager.FindControl<Button>("ToggleBreakpointEnabledButton")!;
        var remove = manager.FindControl<Button>("RemoveBreakpointButton")!;

        await UiTestHost.WaitForAsync(() => manager.ClientSize == new Size(560, 300) && count.Text == "3 breakpoints");
        Assert.True(input.Focus());
        manager.KeyTextInput("Get-UnsubmittedDraft");
        TypeFilter(manager, filter, "DEBUG-script.PS1  hit 3 only");
        await UiTestHost.WaitForAsync(() => count.Text == "1 of 3 shown" && ReferenceEquals(Assert.Single(VisibleRows(grid)), line));
        Assert.Equal("Get-UnsubmittedDraft", input.Text);
        Assert.False(empty.IsEffectivelyVisible);

        Press(manager, Key.Down, PhysicalKey.ArrowDown);
        await UiTestHost.WaitForAsync(() => grid.IsKeyboardFocusWithin && ReferenceEquals(grid.SelectedItem, line) && goTo.IsEffectivelyEnabled);
        TypeFilter(manager, filter, "debug-script.ps1");
        await UiTestHost.WaitForAsync(() => filter.Text == "debug-script.ps1" && count.Text == "1 of 3 shown");
        Assert.Same(line, grid.SelectedItem);

        var client = new Rect(manager.ClientSize);
        Assert.All(new Control[] { filter, clear, count, grid, goTo, remove },
            control => Assert.True(client.Contains(Bounds(manager, control)), $"{control.Name}: {Bounds(manager, control)}"));
        Assert.True(Bounds(manager, filter).Right <= Bounds(manager, clear).Left);
        Assert.True(Bounds(manager, clear).Right <= Bounds(manager, count).Left);
        Assert.True(Bounds(manager, filter).Bottom <= Bounds(manager, grid).Top);
        Assert.True(Bounds(manager, grid).Bottom <= Bounds(manager, goTo).Top);
        var row = Assert.Single(grid.GetVisualDescendants().OfType<DataGridRow>(), candidate =>
            candidate.IsEffectivelyVisible && ReferenceEquals(candidate.DataContext, line));
        var ruleHeader = Assert.Single(grid.GetVisualDescendants().OfType<DataGridColumnHeader>(),
            candidate => Equals(candidate.Content, "Rule / action"));
        var ruleLabel = Assert.Single(ruleHeader.GetVisualDescendants().OfType<TextBlock>(),
            candidate => candidate.Text == "Rule / action");
        Assert.True(Bounds(manager, grid).Contains(Bounds(manager, ruleLabel)));
        Assert.False(Assert.Single(ruleLabel.TextLayout.TextLines).HasCollapsed);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(manager, "breakpoint-manager-filter-560.png", shell.ContentRoot)));
        Assert.True(Bounds(manager, grid).Contains(Bounds(manager, row)),
            $"Grid: {Bounds(manager, grid)}; row: {Bounds(manager, row)}");

        document.CaretLine = 1;
        Click(manager, goTo);
        await UiTestHost.WaitForAsync(() => document.CaretLine == 6);

        TypeFilter(manager, filter, "nothing matches");
        await UiTestHost.WaitForAsync(() => empty.IsEffectivelyVisible && count.Text == "0 of 3 shown" && grid.SelectedItem is null);
        Assert.Equal("No breakpoints match this filter.", empty.Text);
        Assert.Empty(VisibleRows(grid));
        Assert.False(goTo.IsEffectivelyEnabled);
        Assert.False(toggle.IsEffectivelyEnabled);
        Assert.False(remove.IsEffectivelyEnabled);
        Press(manager, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => count.Text == "3 breakpoints");
        Assert.True(filter.IsFocused);
        Assert.False(clear.IsEffectivelyEnabled);
        Assert.Same(runspace.Breakpoints, grid.ItemsSource);
        Assert.Equal(3, runspace.Session.GetBreakpointSnapshot().Count);
    }

    [AvaloniaFact]
    public async Task FilterFollowsNativeRowChangesWithoutRetargetingActionsAcrossRunspaces()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var first = Assert.Single(vm.Runspaces);
        var sensor = await AddNamedAsync(vm, first, BreakpointKind.Command, "Get-Sensor");
        await AddNamedAsync(vm, first, BreakpointKind.Variable, "reading");
        var manager = OpenManager(shell);
        var grid = manager.FindControl<DataGrid>("BreakpointGrid")!;
        var filter = manager.FindControl<TextBox>("BreakpointFilterInput")!;
        var clear = manager.FindControl<Button>("ClearBreakpointFilterButton")!;
        var count = manager.FindControl<TextBlock>("BreakpointFilterCount")!;
        var empty = manager.FindControl<TextBlock>("BreakpointFilterEmptyState")!;
        var toggle = manager.FindControl<Button>("ToggleBreakpointEnabledButton")!;
        var remove = manager.FindControl<Button>("RemoveBreakpointButton")!;
        var input = manager.FindControl<TextBox>("BreakpointTargetInput")!;

        TypeFilter(manager, filter, "get-sensor enabled");
        await UiTestHost.WaitForAsync(() => count.Text == "1 of 2 shown");
        Press(manager, Key.Down, PhysicalKey.ArrowDown);
        Assert.Same(sensor, grid.SelectedItem);
        Click(manager, toggle);
        await UiTestHost.WaitForAsync(() => !sensor.Enabled && count.Text == "0 of 2 shown" && grid.SelectedItem is null);
        Assert.False(toggle.IsEffectivelyEnabled);
        Assert.False(remove.IsEffectivelyEnabled);
        Assert.False(Assert.Single(first.Session.GetBreakpointSnapshot(), breakpoint => breakpoint.Id == sensor.Id).Enabled);

        TypeFilter(manager, filter, "disabled");
        await UiTestHost.WaitForAsync(() => count.Text == "1 of 2 shown");
        Press(manager, Key.Down, PhysicalKey.ArrowDown);
        Assert.Same(sensor, grid.SelectedItem);
        Click(manager, clear);
        await UiTestHost.WaitForAsync(() => filter.IsFocused && count.Text == "2 breakpoints");
        Assert.Same(sensor, grid.SelectedItem);
        TypeFilter(manager, filter, "get-sensor");
        await UiTestHost.WaitForAsync(() => count.Text == "1 of 2 shown");

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var second = vm.SelectedRunspace!;
        await UiTestHost.WaitForAsync(() => count.Text == "0 of 0 shown" && empty.IsEffectivelyVisible);
        Assert.Equal("No breakpoints in this runspace.", empty.Text);
        Assert.Equal("get-sensor", filter.Text);
        Assert.Null(grid.SelectedItem);
        Assert.False(remove.IsEffectivelyEnabled);
        await AddFromManagerAsync("Get-Sensor", "1 of 1 shown");
        var secondSensor = Assert.Single(second.Breakpoints);
        Assert.NotSame(sensor, secondSensor);
        Assert.Same(secondSensor, grid.SelectedItem);
        await AddFromManagerAsync("Get-Other", "1 of 2 shown");
        Assert.Same(secondSensor, Assert.Single(VisibleRows(grid)));
        Assert.Same(secondSensor, grid.SelectedItem);
        Click(manager, remove);
        await UiTestHost.WaitForAsync(() => count.Text == "0 of 1 shown" && grid.SelectedItem is null);
        Assert.Equal("Get-Other", Assert.Single(second.Breakpoints).Trigger);
        Assert.Contains(sensor, first.Breakpoints);
        Assert.False(sensor.Enabled);

        vm.SelectedRunspace = first;
        await UiTestHost.WaitForAsync(() => count.Text == "1 of 2 shown" && ReferenceEquals(Assert.Single(VisibleRows(grid)), sensor));
        Assert.Null(grid.SelectedItem);

        async Task AddFromManagerAsync(string name, string expectedCount)
        {
            Assert.True(input.Focus());
            manager.KeyTextInput(name);
            Press(manager, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => count.Text == expectedCount && string.IsNullOrEmpty(input.Text));
        }
    }

    [AvaloniaFact]
    public async Task BatchKeyboardAndReviewOperateOnlyOnVisibleSelectedRows()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var a = await AddNamedAsync(vm, runspace, BreakpointKind.Command, "Get-PsaBatchAlpha");
        var b = await AddNamedAsync(vm, runspace, BreakpointKind.Command, "Get-PsaBatchBeta");
        var other = await AddNamedAsync(vm, runspace, BreakpointKind.Command, "Get-PsaOther");
        var manager = OpenManager(shell);
        manager.Width = manager.MinWidth;
        manager.Height = manager.MinHeight;
        var grid = manager.FindControl<DataGrid>("BreakpointGrid")!;
        var filter = manager.FindControl<TextBox>("BreakpointFilterInput")!;
        var selection = manager.FindControl<TextBlock>("BreakpointSelectionCount")!;
        var enable = manager.FindControl<Button>("EnableSelectedBreakpointsButton")!;
        var disable = manager.FindControl<Button>("DisableSelectedBreakpointsButton")!;
        var remove = manager.FindControl<Button>("RemoveSelectedBreakpointsButton")!;
        await UiTestHost.WaitForAsync(() => manager.ClientSize == new Size(560, 300) && VisibleRows(grid).Count() == 3);

        Assert.True(grid.Focus());
        Press(manager, Key.A, PhysicalKey.A, RawInputModifiers.Meta);
        await UiTestHost.WaitForAsync(() => selection.Text == "3 selected" && grid.SelectedItems.Count == 3);
        TypeFilter(manager, filter, "Get-PsaBatch");
        await UiTestHost.WaitForAsync(() => selection.Text == "2 selected" && disable.IsEffectivelyEnabled);
        Assert.Equal(new[] { a, b }, grid.SelectedItems.Cast<BreakpointViewModel>());
        Assert.False(enable.IsEffectivelyEnabled);
        Assert.False(manager.FindControl<Button>("RemoveBreakpointButton")!.IsEffectivelyVisible);
        Assert.All(new Control[] { enable, disable, remove, selection },
            control => Assert.True(new Rect(manager.ClientSize).Contains(Bounds(manager, control))));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(manager, "breakpoint-manager-batch-560.png", shell.ContentRoot)));
        Click(manager, disable);
        await UiTestHost.WaitForAsync(() => !a.Enabled && !b.Enabled && enable.IsEffectivelyEnabled);
        Assert.True(other.Enabled);
        Assert.Equal("Disabled 2 of 2 selected breakpoints.", runspace.StatusText);
        Click(manager, enable);
        await UiTestHost.WaitForAsync(() => a.Enabled && b.Enabled && disable.IsEffectivelyEnabled);

        var review = await OpenReviewAsync();
        Assert.True(review.FindControl<Button>("CancelBatchRemovalButton")!.IsFocused);
        Assert.Equal(new[] { $"Get-PsaBatchAlpha (Runspace-wide, #{a.Id})", $"Get-PsaBatchBeta (Runspace-wide, #{b.Id})" },
            review.FindControl<ListBox>("ReviewedBreakpoints")!.ItemsSource!.Cast<string>());
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(review, "breakpoint-batch-removal-review.png", shell.ContentRoot)));
        review.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => !review.IsVisible && remove.IsEffectivelyEnabled);
        Assert.Equal(3, runspace.Session.GetBreakpointSnapshot().Count);

        review = await OpenReviewAsync();
        var context = Assert.IsAssignableFrom<BreakpointEditContext>(vm.CaptureBreakpointEditContext(runspace));
        Assert.True(await runspace.Session.TrySetBreakpointEnabledAsync(a.Id, false, context, TestContext.Current.CancellationToken));
        Click(review, review.FindControl<Button>("ConfirmBatchRemovalButton")!);
        await UiTestHost.WaitForAsync(() => !review.IsVisible && !a.Enabled && runspace.StatusText.Contains("No breakpoints were edited."));
        Assert.Equal(3, runspace.Session.GetBreakpointSnapshot().Count);

        review = await OpenReviewAsync();
        Click(review, review.FindControl<Button>("ConfirmBatchRemovalButton")!);
        await UiTestHost.WaitForAsync(() => runspace.Breakpoints.Count == 1 && grid.SelectedItems.Count == 0);
        Assert.Equal(other.Id, Assert.Single(runspace.Session.GetBreakpointSnapshot()).Id);
        Assert.Equal("Removed 2 of 2 selected breakpoints.", runspace.StatusText);

        async Task<BreakpointBatchRemovalWindow> OpenReviewAsync()
        {
            await UiTestHost.WaitForAsync(() => remove.IsEffectivelyEnabled && remove.IsEffectivelyVisible);
            Click(manager, remove);
            await UiTestHost.WaitForAsync(() => manager.OwnedWindows.OfType<BreakpointBatchRemovalWindow>().Any(window => window.IsVisible));
            return Assert.Single(manager.OwnedWindows.OfType<BreakpointBatchRemovalWindow>());
        }
    }

    private static async Task<BreakpointViewModel> AddNamedAsync(MainWindowViewModel vm, RunspaceTabViewModel runspace,
        BreakpointKind kind, string target)
    {
        var (row, error) = await vm.AddNamedBreakpointAsync(runspace, kind, target, VariableBreakpointAccess.Read, sourcePath: null);
        Assert.Null(error);
        return Assert.IsType<BreakpointViewModel>(row);
    }

    private static BreakpointsWindow OpenManager(UiShellHandle shell)
    {
        shell.Window.FindControl<MenuItem>("BreakpointsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return Assert.Single(shell.Window.OwnedWindows.OfType<BreakpointsWindow>());
    }

    private static void TypeFilter(BreakpointsWindow manager, TextBox filter, string text)
    {
        Press(manager, Key.F, PhysicalKey.F, RawInputModifiers.Control);
        Assert.True(filter.IsFocused);
        manager.KeyTextInput(text);
    }

    private static IEnumerable<BreakpointViewModel> VisibleRows(DataGrid grid) =>
        Assert.IsAssignableFrom<IEnumerable<BreakpointViewModel>>(grid.ItemsSource);

    private static Rect Bounds(Window manager, Control control) => new(control.TranslatePoint(default, manager)!.Value, control.Bounds.Size);

    private static void Click(Window manager, Control control)
    {
        var point = Bounds(manager, control).Center;
        manager.MouseDown(point, MouseButton.Left);
        manager.MouseUp(point, MouseButton.Left);
    }

    private static void Press(Window manager, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        manager.KeyPress(key, modifiers, physicalKey, null);
        manager.KeyRelease(key, modifiers, physicalKey, null);
    }
}
