using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerLocalChangesUiTests
{
    [AvaloniaFact]
    public async Task DebuggerSectionsMakeRoomForWatchWithoutLosingThePausedSelection()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 950;
        window.Height = 700;
        window.SetInspectorPaneWidth(220);
        var runspace = Assert.Single(vm.Runspaces);
        var path = DebuggerLocalChangesTests.ScriptPath;
        var token = TestContext.Current.CancellationToken;
        await vm.OpenDocumentFromPathAsync(path, token);
        Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(path, DebuggerLocalChangesTests.BeforeSample,
            cancellationToken: token));
        window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && runspace.DebuggerLocals.Any(row => row.Name == "aReading"));
        Click(window, window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!);

        var view = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var stack = view.FindControl<ListBox>("CallStackList")!;
        var locals = view.FindControl<DataGrid>("DebuggerLocalsList")!;
        var scroll = view.FindControl<ScrollViewer>("DebuggerDetailsScrollViewer")!;
        var expression = view.FindControl<TextBox>("WatchExpressionInputBox")!;
        var actions = view.FindControl<WrapPanel>("DebugActionBar")!;
        var local = Assert.Single(runspace.DebuggerLocals, row => row.Name == "aReading");
        await UiTestHost.WaitForAsync(() => view.IsEffectivelyVisible && LocalRow() is { Bounds.Height: > 0 } && expression.Bounds.Width > 0);
        Click(window, LocalRow()!);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedDebuggerLocal, local) && runspace.InspectionRequest is null);
        var stop = runspace.CurrentDebuggerStop;
        var frame = runspace.SelectedCallStackFrame;
        var target = runspace.SelectedInspectorTarget;
        var originalInputTop = WatchTop();
        var actionsTop = actions.TranslatePoint(default, view)!.Value.Y;
        var stackToggle = Assert.IsType<ToggleButton>(view.FindControl<ToggleButton>("DebuggerCallStackDisclosure"));
        var localsToggle = Assert.IsType<ToggleButton>(view.FindControl<ToggleButton>("DebuggerLocalsDisclosure"));
        var watchToggle = Assert.IsType<ToggleButton>(view.FindControl<ToggleButton>("DebuggerWatchDisclosure"));

        Click(window, stackToggle);
        Assert.True(localsToggle.Focus());
        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => !stack.IsEffectivelyVisible && !locals.IsEffectivelyVisible && WatchTop() < originalInputTop - 140);
        Assert.Equal(actionsTop, actions.TranslatePoint(default, view)!.Value.Y);
        Assert.True(localsToggle.IsFocused);
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.Same(frame, runspace.SelectedCallStackFrame);
        Assert.Same(local, runspace.SelectedDebuggerLocal);
        Assert.Same(target, runspace.SelectedInspectorTarget);

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => stackToggle.IsChecked == true && localsToggle.IsChecked == true);
        vm.SelectedRunspace = runspace;
        await UiTestHost.WaitForAsync(() => stackToggle.IsChecked == false && localsToggle.IsChecked == false);
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.Same(local, runspace.SelectedDebuggerLocal);
        Assert.Same(target, runspace.SelectedInspectorTarget);

        expression.Text = "$aReading";
        await vm.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        var entry = Assert.Single(runspace.WatchEntries);
        Assert.Equal("Warming up: 1/1", entry.DisplayValue);
        var frameSummary = view.FindControl<TextBlock>("DebuggerCallStackSelection")!;
        var watchSummary = view.FindControl<TextBlock>("DebuggerWatchCount")!;
        Assert.Equal($"Frame {frame!.Index}", frameSummary.Text);
        Assert.Equal("1 expression", watchSummary.Text);
        Assert.False(Assert.Single(frameSummary.TextLayout.TextLines).HasCollapsed);
        Assert.False(Assert.Single(watchSummary.TextLayout.TextLines).HasCollapsed);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-compact-watch-sections-220.png", shell.ContentRoot)));
        Click(window, watchToggle);
        await UiTestHost.WaitForAsync(() => !expression.IsEffectivelyVisible);
        vm.EditWatchEntryCommand.Execute(entry);
        await UiTestHost.WaitForAsync(() => watchToggle.IsChecked == true && expression.IsFocused);
        Assert.Equal(entry.Expression, expression.SelectedText);
        Assert.Same(stop, runspace.CurrentDebuggerStop);

        window.FindControl<Button>("ResetLayoutToolbarButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await UiTestHost.WaitForAsync(() => stackToggle.IsChecked == true && localsToggle.IsChecked == true && stack.IsEffectivelyVisible &&
            locals.IsEffectivelyVisible && ReferenceEquals(locals.SelectedItem, local));
        Assert.Same(stop, runspace.CurrentDebuggerStop);

        double WatchTop() => expression.TranslatePoint(default, scroll)!.Value.Y + scroll.Offset.Y;
        DataGridRow? LocalRow() => locals.GetVisualDescendants().OfType<DataGridRow>()
            .FirstOrDefault(row => ReferenceEquals(row.DataContext, local));
    }

    [AvaloniaFact]
    public async Task NarrowLocalFiltersKeepTheExactSnapshotAndNeverRetargetProperties()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1080;
        window.Height = 850;
        window.SetInspectorPaneWidth(220);
        var runspace = Assert.Single(vm.Runspaces);
        var path = DebuggerLocalChangesTests.ScriptPath;
        await vm.OpenDocumentFromPathAsync(path, TestContext.Current.CancellationToken);
        Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(path, DebuggerLocalChangesTests.BeforeSample,
            cancellationToken: TestContext.Current.CancellationToken));

        window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && CurrentReading() == "Warming up: 1/1");
        Click(window, window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!);
        window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && CurrentReading() == "Warming up: 1/0");

        var debugger = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var stack = debugger.FindControl<ListBox>("CallStackList")!;
        var grid = debugger.FindControl<DataGrid>("DebuggerLocalsList")!;
        var input = debugger.FindControl<TextBox>("DebuggerLocalFilterBox")!;
        var changed = debugger.FindControl<ToggleButton>("ChangedDebuggerLocalsButton")!;
        var empty = debugger.FindControl<TextBlock>("NoMatchingDebuggerLocals")!;
        var count = debugger.FindControl<TextBlock>("DebuggerLocalsCount")!;
        var caller = Assert.Single(runspace.CallStackFrames, frame =>
            frame.Index > runspace.SelectedCallStackFrame!.Index && frame.FunctionName == "Invoke-SensorCheck");
        Click(window, stack.GetVisualDescendants().OfType<ListBoxItem>().Single(row => ReferenceEquals(row.DataContext, caller)));
        await UiTestHost.WaitForAsync(() => CurrentReading() == "Online: 1/1" && input.Bounds.Width > 0);

        var local = Assert.Single(runspace.DebuggerLocals, row => row.Name == "aReading");
        var total = runspace.DebuggerLocals.Count;
        Click(window, grid.GetVisualDescendants().OfType<DataGridRow>().First(row => ReferenceEquals(row.DataContext, local)));
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedDebuggerLocal, local));
        var propertyTarget = Assert.IsType<InspectorTargetViewModel>(runspace.SelectedInspectorTarget);
        var stop = runspace.CurrentDebuggerStop;
        Assert.False(grid.Columns.Single(column => Equals(column.Header, "Type")).IsVisible);
        Assert.Contains(local.TypeName, local.ValueTooltip, StringComparison.Ordinal);

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var otherRunspace = Assert.IsType<RunspaceTabViewModel>(vm.SelectedRunspace);
        Assert.NotSame(runspace, otherRunspace);
        Assert.Null(otherRunspace.SelectedDebuggerLocal);
        var runspaceStrip = UiTestHost.FindRequiredDescendant<ListBox>(window, "RunspaceStrip");
        await UiTestHost.WaitForAsync(() => runspaceStrip.ContainerFromItem(runspace) is ListBoxItem { Bounds.Width: > 0 });
        Click(window, (ListBoxItem)runspaceStrip.ContainerFromItem(runspace)!);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(vm.SelectedRunspace, runspace) &&
            ReferenceEquals(grid.ItemsSource, runspace.DebuggerLocalRows));
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.Same(caller, runspace.SelectedCallStackFrame);
        Assert.Same(propertyTarget, runspace.SelectedInspectorTarget);
        Assert.Same(local, runspace.SelectedDebuggerLocal);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(local, grid.SelectedItem));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-locals-runspace-return.png", shell.ContentRoot)));

        Assert.True(grid.Focus());
        window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        Assert.True(input.IsFocused);
        window.KeyTextInput(" $AREADING ");
        await UiTestHost.WaitForAsync(() => count.Text == $"1 of {total}");
        Assert.Same(local, Assert.Single(VisibleLocals()));
        Assert.Same(local, grid.SelectedItem);
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        Assert.True(grid.IsKeyboardFocusWithin);
        Assert.Same(local, runspace.SelectedDebuggerLocal);
        Assert.Same(propertyTarget, runspace.SelectedInspectorTarget);
        window.KeyPress(Key.F, RawInputModifiers.Meta, PhysicalKey.F, null);
        Assert.True(input.IsFocused);
        Assert.Equal(" $AREADING ", input.SelectedText);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-locals-keyboard-filter-220.png", shell.ContentRoot)));
        Click(window, changed);
        Assert.True(runspace.ShowChangedDebuggerLocals);
        Assert.Same(local, grid.SelectedItem);

        Assert.True(input.Focus());
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => string.IsNullOrEmpty(input.Text) && VisibleLocals().Length > 1);
        Assert.All(VisibleLocals(), row => Assert.True(row.HasChange));
        Assert.True(Assert.Single(count.TextLayout.TextLines).Width <= count.Bounds.Width + 1);
        Assert.True(input.Bounds.Right + 3 <= changed.Bounds.Left && changed.Bounds.Width > 0);
        var row = grid.GetVisualDescendants().OfType<DataGridRow>().First(item => ReferenceEquals(item.DataContext, local));
        var nameCell = row.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "aReading");
        Assert.False(Assert.Single(nameCell.TextLayout.TextLines).HasCollapsed);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-locals-filter-220.png", shell.ContentRoot)));

        window.SetInspectorPaneWidth(340);
        await UiTestHost.WaitForAsync(() => grid.Columns.Single(column => Equals(column.Header, "Type")).IsVisible);
        Assert.Same(local, grid.SelectedItem);

        window.KeyTextInput("no-matching-local");
        await UiTestHost.WaitForAsync(() => empty.IsEffectivelyVisible && !grid.IsEffectivelyVisible);
        Assert.Equal($"0 of {total}", count.Text);
        Assert.Null(runspace.SelectedDebuggerLocal);
        Assert.Same(propertyTarget, runspace.SelectedInspectorTarget);
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        Assert.True(input.IsFocused);
        Assert.Null(runspace.SelectedDebuggerLocal);

        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Click(window, changed);
        Assert.True(input.Focus());
        window.KeyTextInput("System.Int32");
        await UiTestHost.WaitForAsync(() => VisibleLocals().Any(row => row.Name == "bLimit"));
        Assert.All(VisibleLocals(), row => Assert.Equal("System.Int32", row.TypeName));
        Assert.Equal(total, runspace.DebuggerLocals.Count);
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        Assert.True(grid.IsKeyboardFocusWithin);
        Assert.Same(VisibleLocals()[0], runspace.SelectedDebuggerLocal);
        Assert.Same(runspace.SelectedDebuggerLocal, grid.SelectedItem);
        Assert.Same(caller, runspace.SelectedCallStackFrame);
        Assert.Same(stop, runspace.CurrentDebuggerStop);

        await vm.StopCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsDebuggerStopped && !input.IsEffectivelyVisible && !empty.IsEffectivelyVisible);

        string? CurrentReading() => runspace.DebuggerLocals.FirstOrDefault(row => row.Name == "aReading")?.DisplayValue;
        DebuggerVariableViewModel[] VisibleLocals() => runspace.DebuggerLocalRows.OfType<DebuggerVariableViewModel>().ToArray();
    }

    [AvaloniaFact]
    public async Task StepHistoryHighlightsChangedLocalsAndShowsThePriorCapture()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1160;
        window.Height = 840;
        window.SetInspectorPaneWidth(315);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var path = DebuggerLocalChangesTests.ScriptPath;
        await shell.ViewModel.OpenDocumentFromPathAsync(path, TestContext.Current.CancellationToken);
        foreach (var line in new[] { DebuggerLocalChangesTests.BeforeSample, DebuggerLocalChangesTests.AfterSample })
        {
            Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(path, line,
                cancellationToken: TestContext.Current.CancellationToken));
        }

        window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && Local("aReading")?.DisplayValue == "Warming up: 1/1");
        Click(window, window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!);
        var debugger = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var stack = debugger.FindControl<ListBox>("CallStackList")!;
        var grid = debugger.FindControl<DataGrid>("DebuggerLocalsList")!;
        var button = debugger.FindControl<Button>("ViewLocalValueButton")!;
        await UiTestHost.WaitForAsync(() => Indicator("aReading") is not null);
        Assert.False(Indicator("aReading")!.IsVisible);

        window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        await UiTestHost.WaitForAsync(() => Local("aReading")?.DisplayValue == "Warming up: 1/0");
        var inner = runspace.SelectedCallStackFrame!;
        var caller = Assert.Single(runspace.CallStackFrames, frame => frame.Index > inner.Index && frame.FunctionName == "Invoke-SensorCheck");
        Click(window, stack.GetVisualDescendants().OfType<ListBoxItem>().Single(row => ReferenceEquals(row.DataContext, caller)));
        await UiTestHost.WaitForAsync(() => Local("aReading")?.DisplayValue == "Online: 1/1" && Indicator("aReading")?.IsEffectivelyVisible == true);
        Assert.Equal(DebuggerLocalChangesTests.BeforeSample, shell.ViewModel.SelectedDocument?.CurrentExecutionLine);
        Assert.False(Indicator("bLimit")!.IsVisible);
        Assert.False(Indicator("cSensor")!.IsVisible);
        Assert.Equal("Changed since previous stop", AutomationProperties.GetHelpText(Row("aReading")!.GetVisualDescendants()
            .OfType<TextBlock>().Single(label => label.Name == "LocalCellValue")));

        window.SetInspectorPaneWidth(220);
        await UiTestHost.WaitForAsync(() => grid.Bounds.Width is > 0 and <= 220 && Indicator("aReading")?.IsEffectivelyVisible == true);
        var indicator = Indicator("aReading")!;
        var valueCell = Row("aReading")!.GetVisualDescendants().OfType<DataGridCell>()
            .Single(cell => cell.GetVisualDescendants().Contains(indicator));
        var indicatorPosition = indicator.TranslatePoint(default, valueCell)!.Value;
        Assert.True(indicatorPosition.X >= 0 && indicatorPosition.X + indicator.Bounds.Width <= valueCell.Bounds.Width);

        window.SetInspectorPaneWidth(315);
        await UiTestHost.WaitForAsync(() => grid.Bounds.Width > 280);
        Click(window, Row("aReading")!);
        await UiTestHost.WaitForAsync(() => runspace.SelectedDebuggerLocal?.Name == "aReading" && button.IsEnabled);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-scalar-local-changes.png", shell.ContentRoot)));

        Assert.True(button.Focus());
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        var flyout = Assert.IsType<Flyout>(button.Flyout);
        var contents = Assert.IsType<StackPanel>(flyout.Content);
        await UiTestHost.WaitForAsync(() => flyout.IsOpen && contents.IsEffectivelyVisible);
        var previous = contents.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PreviousLocalValueBox");
        Assert.Equal("Warming up: 1/1", previous.Text);
        Assert.True(previous.IsReadOnly && previous.IsEffectivelyVisible);
        var popup = TopLevel.GetTopLevel(previous)!;
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(popup, "debugger-previous-local-value.png", shell.ContentRoot)));

        await shell.ViewModel.StopCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsDebuggerStopped && !flyout.IsOpen);

        DebuggerVariableViewModel? Local(string name) => runspace.DebuggerLocals.SingleOrDefault(local => local.Name == name);
        DataGridRow? Row(string name) => grid.GetVisualDescendants().OfType<DataGridRow>()
            .FirstOrDefault(row => row.DataContext is DebuggerVariableViewModel local && local.Name == name && row.Bounds.Height > 0);
        Ellipse? Indicator(string name) => Row(name)?.GetVisualDescendants().OfType<Ellipse>()
            .SingleOrDefault(ellipse => ellipse.Name == "LocalChangeIndicator");
    }

    private static void Click(Window window, Control target)
    {
        var position = target.TranslatePoint(target.Bounds.Center - target.Bounds.Position, window)!.Value;
        window.MouseDown(position, MouseButton.Left);
        window.MouseUp(position, MouseButton.Left);
    }
}
