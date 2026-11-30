using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerFrameNavigationUiTests
{
    private static readonly string EntryPath = TestPaths.GetFixturePath("DebuggerFrameNavigation", "entry.ps1");
    private static readonly string CallerPath = TestPaths.GetFixturePath("DebuggerFrameNavigation", "caller.ps1");
    private static readonly string LeafPath = TestPaths.GetFixturePath("DebuggerFrameNavigation", "leaf.ps1");

    [AvaloniaFact]
    public async Task NarrowStoppedInspectorKeepsLongFramesNavigableAndLocalValuesReadable()
    {
        var sessions = new TestSessions();
        await using var shell = await LaunchAsync(sessions);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var path = TestPaths.GetFixturePath("DebuggerFrameNavigation",
            "stopped-with-a-long-script-name-and-long-function-names.ps1");
        shell.Window.Width = 1080;
        shell.Window.Height = 820;
        shell.Window.SetInspectorPaneWidth(220);
        await vm.OpenDocumentFromPathAsync(path, TestContext.Current.CancellationToken);
        Assert.NotNull(await sessions[runspace].ToggleLineBreakpointAsync(path, 3,
            cancellationToken: TestContext.Current.CancellationToken));

        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && vm.SelectedDocument?.CurrentExecutionLine == 3);
        await ClickAsync(shell.Window, shell.Window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!);
        var debugger = shell.Window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var stack = debugger.FindControl<ListBox>("CallStackList")!;
        var grid = debugger.FindControl<DataGrid>("DebuggerLocalsList")!;
        var button = debugger.FindControl<Button>("ViewLocalValueButton")!;
        var scroll = debugger.FindControl<ScrollViewer>("DebuggerDetailsScrollViewer")!;
        var active = Assert.IsType<DebuggerCallStackFrameViewModel>(runspace.SelectedCallStackFrame);
        var caller = Assert.Single(runspace.CallStackFrames, frame =>
            frame.FunctionName == "Invoke-LongNamedCallerForTheNarrowDebuggerInspector");
        ListBoxItem? FindFrameRow(DebuggerCallStackFrameViewModel frame) => stack.GetVisualDescendants().OfType<ListBoxItem>()
            .SingleOrDefault(row => ReferenceEquals(row.DataContext, frame) && row.Bounds.Height > 0);
        await UiTestHost.WaitForAsync(() => stack.IsEffectivelyVisible && stack.Bounds.Width > 0 &&
            FindFrameRow(active) is not null && FindFrameRow(caller) is not null);

        var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(stack);
        var activeRow = FindFrameRow(active)!;
        var callerRow = FindFrameRow(caller)!;
        Assert.True(BoundsIn(activeRow, viewport).Bottom <= BoundsIn(callerRow, viewport).Top + 1);
        foreach (var (frame, row) in new[] { (active, activeRow), (caller, callerRow) })
        {
            Assert.InRange(BoundsIn(row, viewport).Bottom, 0, viewport.Bounds.Height + 1);
            var labels = row.GetVisualDescendants().OfType<TextBlock>().ToArray();
            Assert.Equal(2, labels.Length);
            Assert.Equal(frame.FunctionName, labels[0].Text);
            Assert.StartsWith($"Line {frame.FrameInfo.Line}:", labels[1].Text, StringComparison.Ordinal);
            Assert.All(labels, label =>
            {
                Assert.True(Assert.Single(label.TextLayout.TextLines).HasCollapsed);
                AssertFitsHorizontally(label, row);
            });
        }
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debugger-narrow-stopped.png", shell.ContentRoot)));

        var callerLocation = callerRow.GetVisualDescendants().OfType<TextBlock>().Last();
        var pathTip = Assert.IsType<TextBlock>(ToolTip.GetTip(callerLocation));
        shell.Window.MouseMove(BoundsIn(callerLocation, shell.Window).Center);
        await UiTestHost.WaitForAsync(() => ToolTip.GetIsOpen(callerLocation) && pathTip.Bounds.Width > 0);
        Assert.Equal($"{path}:{caller.FrameInfo.Line}:{caller.FrameInfo.Column}", pathTip.Text);
        Assert.True(pathTip.TextLayout.TextLines.Count > 1);

        var document = vm.SelectedDocument!;
        await ClickAsync(shell.Window, activeRow);
        shell.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedCallStackFrame, caller) && document.CaretLine == 9);
        Assert.True(stack.IsKeyboardFocusWithin);
        Assert.Equal(3, document.CurrentExecutionLine);

        const string localName = "aaaLongLocalNameForTheNarrowDebuggerInspector";
        var local = Assert.Single(runspace.DebuggerLocals, item => item.Name == localName);
        Assert.NotSame(local, runspace.SelectedDebuggerLocal);
        DataGridRow? FindLocalRow() => grid.GetVisualDescendants().OfType<DataGridRow>().SingleOrDefault(
            row => ReferenceEquals(row.DataContext, local) && row.Bounds.Height > 0);
        await UiTestHost.WaitForAsync(() => FindLocalRow() is not null);
        await ClickAsync(shell.Window, FindLocalRow()!);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedDebuggerLocal, local));

        var inspector = shell.Window.FindControl<Border>("InspectorPane")!;
        foreach (var width in new[] { 220, 360, 220 })
        {
            shell.Window.SetInspectorPaneWidth(width);
            await UiTestHost.WaitForAsync(() => Math.Abs(inspector.Bounds.Width - width) <= 1 && FindLocalRow() is not null);
            Assert.True(scroll.Extent.Width <= scroll.Viewport.Width + 1);
            AssertFitsHorizontally(button, debugger);
            Assert.Same(local, grid.SelectedItem);
            Assert.Same(caller, stack.SelectedItem);
            var renderedCells = FindLocalRow()!.GetVisualDescendants().OfType<DataGridCell>()
                .Where(cell => cell.IsEffectivelyVisible)
                .Select(cell => (Cell: cell, Label: cell.Content as TextBlock ?? cell.GetVisualDescendants()
                    .OfType<TextBlock>().SingleOrDefault(label => label.Name == "LocalCellValue")))
                .Where(item => item.Label is not null).OrderBy(item => BoundsIn(item.Cell, grid).Left).ToArray();
            var cells = renderedCells.Select(item => item.Cell).ToArray();
            var labels = renderedCells.Select(item => item.Label!).ToArray();
            Assert.Equal(width == 220 ? new[] { localName, local.DisplayValue } : new[] { localName, local.DisplayValue, "System.String" },
                labels.Select(label => label.Text));
            for (var index = 0; index < cells.Length; index++)
            {
                AssertFitsHorizontally(cells[index], grid);
                AssertFitsHorizontally(labels[index], cells[index]);
            }
            for (var index = 1; index < cells.Length; index++)
            {
                var previous = BoundsIn(labels[index - 1], grid);
                var current = BoundsIn(labels[index], grid);
                Assert.True(previous.Right <= current.Left + 1,
                    $"Adjacent local labels overlap with a {width}px inspector: {previous} and {current}.");
            }
            if (width == 220)
            {
                Assert.True(Assert.Single(labels[0].TextLayout.TextLines).HasCollapsed);
            }
        }

        Assert.True(button.Focus());
        shell.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        var flyout = Assert.IsType<Flyout>(button.Flyout);
        var details = Assert.IsType<StackPanel>(flyout.Content);
        var value = Assert.Single(details.Children.OfType<TextBox>());
        await UiTestHost.WaitForAsync(() => flyout.IsOpen && value.IsFocused);
        Assert.Equal(new[] { localName, "System.String" }, details.Children.OfType<TextBlock>().Select(label => label.Text));
        var expectedValue = string.Concat(Enumerable.Repeat("abcdefghij", 16)) + "\ncaller value tail";
        Assert.Equal(expectedValue, value.Text);
        Assert.True(value.IsReadOnly);
        var popup = TopLevel.GetTopLevel(value)!;
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(popup, "debugger-narrow-local-value.png", shell.ContentRoot)));
        popup.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
        popup.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
        Assert.Equal(expectedValue, await popup.Clipboard!.TryGetTextAsync());
        popup.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && button.IsFocused);

        shell.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => flyout.IsOpen);
        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !button.IsEffectivelyVisible && !flyout.IsOpen);
    }

    private static Rect BoundsIn(Control child, Control parent) =>
        new(child.TranslatePoint(default, parent)!.Value, child.Bounds.Size);

    private static void AssertFitsHorizontally(Control child, Control parent)
    {
        var bounds = BoundsIn(child, parent);
        Assert.True(bounds.Width > 0 && bounds.Left >= -1 && bounds.Right <= parent.Bounds.Width + 1,
            $"{child} spans {bounds.Left} to {bounds.Right} within a control {parent.Bounds.Width} wide.");
    }

    [AvaloniaFact]
    public async Task RevealsUnopenedStopAndCallerWithoutMovingExecutionMarkerOrLosingEdits()
    {
        var sessions = new TestSessions();
        await using var shell = await LaunchAsync(sessions);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            shell.Window.Width = 1024;
            shell.Window.Height = 720;
        });
        var entry = await OpenEntryWithBreakpointsAsync(vm, sessions[runspace], 2);

        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument is { CurrentExecutionLine: 2 } document &&
            document.SourcePath == LeafPath);
        var leaf = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
        Assert.Equal(2, leaf.CaretLine);
        var stoppedLocation = runspace.DebugLocation;
        Assert.StartsWith("Paused at leaf.ps1:2:", stoppedLocation, StringComparison.Ordinal);
        Assert.Equal(LeafPath, runspace.SelectedCallStackFrame!.FrameInfo.ScriptPath);
        Assert.Null(entry.CurrentExecutionLine);
        Assert.DoesNotContain(vm.Documents, document => document.SourcePath == CallerPath);

        var debugger = shell.Window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var debuggerToggle = shell.Window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!;
        await ClickAsync(shell.Window, debuggerToggle);
        var stack = debugger.FindControl<ListBox>("CallStackList")!;
        var activeFrame = runspace.SelectedCallStackFrame;
        var callerFrame = Assert.Single(runspace.CallStackFrames, frame => frame.FrameInfo.ScriptPath == CallerPath);
        Assert.True(callerFrame.Index > activeFrame.Index);
        Assert.Equal(3, callerFrame.FrameInfo.Line);

        ListBoxItem? FindCallerRow() => stack.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault(row =>
            ReferenceEquals(row.DataContext, callerFrame) && row.IsEffectivelyVisible && row.Bounds.Height > 0);
        await UiTestHost.WaitForAsync(() => FindCallerRow() is not null);
        await ClickAsync(shell.Window, FindCallerRow()!);
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument is { CaretLine: 3 } document && document.SourcePath == CallerPath);
        var caller = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
        await UiTestHost.WaitForAsync(() => shell.Window.GetVisualDescendants().OfType<TextEditor>()
            .Any(editor => editor.Text == caller.Text && editor.TextArea.Caret.Line == 3));
        Assert.Null(caller.CurrentExecutionLine);
        Assert.Equal(2, leaf.CurrentExecutionLine);
        Assert.Equal(stoppedLocation, runspace.DebugLocation);
        Assert.Same(callerFrame, runspace.SelectedCallStackFrame);
        Assert.True(stack.IsKeyboardFocusWithin);
        Assert.Contains(runspace.DebuggerLocals, local => local.Name == "callerValue");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debugger-caller-source.png", shell.ContentRoot)));

        var savedText = caller.Text;
        caller.Text += "\n# Unsaved edit";
        stack.SelectedItem = activeFrame;
        Assert.Same(leaf, vm.SelectedDocument);
        var rememberedOffset = caller.CaretOffset;
        var callerCaretRevealed = false;
        caller.DebuggerCaretRevealRequested += () => callerCaretRevealed = true;
        stack.SelectedItem = callerFrame;
        Assert.Same(caller, vm.SelectedDocument);
        Assert.True(callerCaretRevealed);
        Assert.Equal(rememberedOffset, caller.CaretOffset);
        Assert.True(caller.IsDirty);
        Assert.Equal(savedText + "\n# Unsaved edit", caller.Text);

        runspace.CommandText = "$callerValue";
        await vm.RunCommandCommand.ExecuteAsync(null);
        Assert.Same(caller, vm.SelectedDocument);
        Assert.Same(callerFrame, stack.SelectedItem);
        Assert.Equal(3, caller.CaretLine);
        Assert.Equal(2, leaf.CurrentExecutionLine);
        await UiTestHost.WaitForAsync(() => runspace.ResultRows.OfType<string>().Contains("caller-scope"));

        vm.SelectedDocument = entry;
        runspace.CommandText = "42";
        await vm.RunCommandCommand.ExecuteAsync(null);
        Assert.Same(entry, vm.SelectedDocument);
        Assert.Same(callerFrame, runspace.SelectedCallStackFrame);

        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && leaf.CurrentExecutionLine is null);
        Assert.Equal(savedText, await File.ReadAllTextAsync(CallerPath, TestContext.Current.CancellationToken));
    }

    [AvaloniaFact]
    public async Task ShowNextStatementReturnsFromCallerAndAnotherTabWithoutChangingTheDebuggerContext()
    {
        var sessions = new TestSessions();
        await using var shell = await LaunchAsync(sessions);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var entry = await OpenEntryWithBreakpointsAsync(vm, sessions[runspace], 2);
        var menu = shell.Window.FindControl<MenuItem>("ShowNextStatementMenuItem")!;
        var debugMenu = Assert.IsType<MenuItem>(menu.Parent);
        var debugger = shell.Window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var button = debugger.FindControl<Button>("ShowNextStatementButton")!;
        Assert.False(vm.ShowNextStatementCommand.CanExecute(null));

        shell.Window.Width = 1080;
        shell.Window.Height = 820;
        shell.Window.SetInspectorPaneWidth(220);
        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument is { SourcePath: var path, CurrentExecutionLine: 2 } && path == LeafPath);
        var leaf = vm.SelectedDocument!;
        var stop = Assert.IsType<DebugStopInfo>(runspace.CurrentDebuggerStop);
        Assert.Equal((2, 5), (stop.Line, stop.Column));
        var caller = Assert.Single(runspace.CallStackFrames, frame => frame.FrameInfo.ScriptPath == CallerPath);
        runspace.SelectedCallStackFrame = caller;
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.SourcePath == CallerPath);
        Assert.False(vm.NavigateSourceBackCommand.CanExecute(null));
        await ClickAsync(shell.Window, shell.Window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!);
        await UiTestHost.WaitForAsync(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width > 0);
        AssertFitsHorizontally(button, debugger);

        runspace.WatchExpressionInput = "$callerValue";
        await vm.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        var watch = Assert.Single(runspace.WatchEntries);
        Assert.Equal("caller-scope", watch.DisplayValue);
        var watchVersion = watch.WatchRequestVersion;
        var contextVersion = runspace.WatchContextVersion;
        var transcript = runspace.ConsoleTranscript;
        leaf.CaretLine = leaf.CaretColumn = 1;
        leaf.CaretOffset = 0;

        await ClickAsync(shell.Window, button);
        await AssertReturnedAsync();
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debugger-show-next-statement.png", shell.ContentRoot)));

        vm.SelectedDocument = entry;
        leaf.CaretLine = leaf.CaretColumn = 1;
        leaf.CaretOffset = 0;
        await ClickAsync(shell.Window, debugMenu);
        await UiTestHost.WaitForAsync(() => debugMenu.IsSubMenuOpen && menu.IsEffectivelyEnabled && menu.Bounds.Width > 0);
        await ClickAsync(TopLevel.GetTopLevel(menu)!, menu);
        await AssertReturnedAsync();
        vm.NavigateSourceBackCommand.Execute(null);
        Assert.Same(entry, vm.SelectedDocument);
        Assert.Equal(stop.StopId, runspace.CurrentDebuggerStop?.StopId);
        vm.NavigateSourceForwardCommand.Execute(null);
        await AssertReturnedAsync();

        var runningText = leaf.Text;
        leaf.Text = "# edited before the paused line\n" + runningText;
        vm.SelectedDocument = entry;
        await vm.ShowNextStatementCommand.ExecuteAsync(null);
        Assert.Same(entry, vm.SelectedDocument);
        Assert.Contains("no longer matches", vm.StatusText);
        Assert.Equal(stop.StopId, runspace.CurrentDebuggerStop?.StopId);
        leaf.Text = runningText;
        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !vm.ShowNextStatementCommand.CanExecute(null));

        async Task AssertReturnedAsync()
        {
            await UiTestHost.WaitForAsync(() => ReferenceEquals(leaf, vm.SelectedDocument) &&
                shell.Window.GetVisualDescendants().OfType<TextEditor>().Any(editor => editor.IsEffectivelyVisible &&
                    editor.Text == leaf.Text && editor.TextArea.Caret.Line == stop.Line && editor.TextArea.Caret.Column == stop.Column));
            Assert.Equal((stop.Line, stop.Column), (leaf.CaretLine, leaf.CaretColumn));
            Assert.Equal(stop.StopId, runspace.CurrentDebuggerStop?.StopId);
            Assert.Same(caller, runspace.SelectedCallStackFrame);
            Assert.Equal(contextVersion, runspace.WatchContextVersion);
            Assert.Equal(watchVersion, watch.WatchRequestVersion);
            Assert.Equal("caller-scope", watch.DisplayValue);
            Assert.Equal(transcript, runspace.ConsoleTranscript);
        }
    }

    [AvaloniaTheory]
    [InlineData("matching file")]
    [InlineData("new stop")]
    [InlineData("changed file")]
    [InlineData("missing file")]
    public async Task ShowNextStatementReopensSourceOnlyWhenItStillMatchesTheExactStop(string change)
    {
        var files = new DelayedWorkspaceFiles(LeafPath, skipReads: 1);
        var sessions = new TestSessions();
        await using var shell = await LaunchAsync(sessions, files);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        await vm.OpenDocumentFromPathAsync(LeafPath, TestContext.Current.CancellationToken);
        var leaf = vm.SelectedDocument!;
        var entry = await OpenEntryWithBreakpointsAsync(vm, sessions[runspace], 2, 3);
        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => leaf.CurrentExecutionLine == 2);
        var firstStop = Assert.IsType<DebugStopInfo>(runspace.CurrentDebuggerStop);
        vm.SelectedDocument = entry;
        await vm.CloseDocumentCommand.ExecuteAsync(leaf);
        Assert.DoesNotContain(leaf, vm.Documents);

        var reveal = vm.ShowNextStatementCommand.ExecuteAsync(null);
        await files.WaitForReadAsync();
        Assert.False(reveal.IsCompleted);
        if (change == "new stop")
        {
            await vm.ContinueDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => runspace.CurrentDebuggerStop is { Line: 3 } &&
                vm.SelectedDocument is { CurrentExecutionLine: 3, CaretLine: 3 } document && document.SourcePath == LeafPath);
            var secondStop = Assert.IsType<DebugStopInfo>(runspace.CurrentDebuggerStop);
            Assert.NotEqual(firstStop.StopId, secondStop.StopId);
            var nextDocument = vm.SelectedDocument;
            vm.SelectedDocument = entry;
            Assert.True(vm.ShowNextStatementCommand.CanExecute(null));
            await vm.ShowNextStatementCommand.ExecuteAsync(null);
            Assert.Same(nextDocument, vm.SelectedDocument);
            var nextStatus = vm.StatusText;
            await files.ReleaseReadAsync();
            await reveal;
            Assert.Same(nextDocument, vm.SelectedDocument);
            Assert.Equal(3, nextDocument!.CaretLine);
            Assert.Equal(nextStatus, vm.StatusText);
            Assert.Equal(secondStop.StopId, runspace.CurrentDebuggerStop?.StopId);
        }
        else if (change == "matching file")
        {
            await files.ReleaseReadAsync();
            await reveal;
            var reopened = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
            Assert.NotSame(leaf, reopened);
            Assert.Equal(LeafPath, reopened.SourcePath);
            Assert.Equal((firstStop.Line, firstStop.Column), (reopened.CaretLine, reopened.CaretColumn));
            Assert.Equal(firstStop.StopId, runspace.CurrentDebuggerStop?.StopId);
        }
        else
        {
            var previousCaret = entry.CaretOffset;
            await files.ReleaseReadAsync(missing: change == "missing file", overrideText: "'replacement source'\n");
            await reveal;
            Assert.Same(entry, vm.SelectedDocument);
            Assert.Equal(previousCaret, entry.CaretOffset);
            Assert.DoesNotContain(vm.Documents, document => document.SourcePath == LeafPath);
            Assert.Equal(firstStop.StopId, runspace.CurrentDebuggerStop?.StopId);
            Assert.Contains(change == "missing file" ? "unavailable" : "no longer matches", vm.StatusText);
        }

        await sessions[runspace].ResumeDebuggerAsync(DebugResumeActionKind.Stop, TestContext.Current.CancellationToken);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
    }

    private static Task ClickAsync(TopLevel window, Control control) => Dispatcher.UIThread.InvokeAsync(() =>
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }).GetTask();

    [AvaloniaTheory]
    [InlineData("current")]
    [InlineData("removed")]
    [InlineData("next stop")]
    public async Task DelayedGoToBreakpointOnlyOpensTheCurrentSourceRequest(string change)
    {
        var targetPath = TestPaths.GetFixturePath("debug-script.ps1");
        var files = new DelayedWorkspaceFiles(targetPath);
        var sessions = new TestSessions();
        await using var shell = await LaunchAsync(sessions, files);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var token = TestContext.Current.CancellationToken;
        await OpenEntryWithBreakpointsAsync(vm, sessions[runspace], 2, 3);
        var native = Assert.IsType<BreakpointInfo>(await sessions[runspace].ToggleLineBreakpointAsync(targetPath, 6, column: 5,
            cancellationToken: token));

        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument is { CurrentExecutionLine: 2 } doc && doc.SourcePath == LeafPath);
        var leaf = vm.SelectedDocument!;
        var firstStop = Assert.IsType<DebugStopInfo>(runspace.CurrentDebuggerStop);
        var target = Assert.Single(runspace.Breakpoints, row => row.Id == native.Id);
        var navigation = vm.GoToBreakpointAsync(target);
        await files.WaitForReadAsync();
        Assert.False(navigation.IsCompleted);
        Assert.DoesNotContain(vm.Documents, doc => doc.SourcePath == targetPath);

        if (change == "removed")
        {
            await vm.RemoveBreakpointCommand.ExecuteAsync(target);
            await UiTestHost.WaitForAsync(() => !runspace.Breakpoints.Contains(target));
            Assert.DoesNotContain(sessions[runspace].GetBreakpointSnapshot(), breakpoint => breakpoint.Id == native.Id);
        }
        else if (change == "next stop")
        {
            await vm.StepOverCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => leaf is { CurrentExecutionLine: 3, CaretLine: 3 });
            Assert.NotEqual(firstStop.StopId, runspace.CurrentDebuggerStop?.StopId);
        }

        var stopId = runspace.CurrentDebuggerStop?.StopId;
        var caret = leaf.CaretOffset;
        var status = vm.StatusText;
        await files.ReleaseReadAsync();
        Assert.Equal(change == "current", await navigation);
        Assert.Equal(stopId, runspace.CurrentDebuggerStop?.StopId);
        Assert.Equal(caret, leaf.CaretOffset);
        if (change == "current")
        {
            Assert.Equal(targetPath, vm.SelectedDocument?.SourcePath);
            Assert.Equal((6, 5), (vm.SelectedDocument!.CaretLine, vm.SelectedDocument.CaretColumn));
        }
        else
        {
            Assert.Same(leaf, vm.SelectedDocument);
            Assert.DoesNotContain(vm.Documents, doc => doc.SourcePath == targetPath);
            Assert.Equal(status, vm.StatusText);
        }
        if (change == "next stop")
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debugger-breakpoint-navigation-retired.png", shell.ContentRoot)));
        }

        await sessions[runspace].ResumeDebuggerAsync(DebugResumeActionKind.Stop, token);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
    }

    [AvaloniaFact]
    public async Task MissingCallerSourceRemainsSelectableAndReportsUnavailableSource()
    {
        var files = new DelayedWorkspaceFiles(CallerPath);
        var sessions = new TestSessions();
        await using var shell = await LaunchAsync(sessions, files);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        await OpenEntryWithBreakpointsAsync(vm, sessions[runspace], 2);

        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument is { CurrentExecutionLine: 2 } document &&
            document.SourcePath == LeafPath);
        var leaf = vm.SelectedDocument!;
        shell.Window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var debugger = shell.Window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var stack = debugger.FindControl<ListBox>("CallStackList")!;
        var callerFrame = Assert.Single(runspace.CallStackFrames, frame => frame.FrameInfo.ScriptPath == CallerPath);
        stack.SelectedItem = callerFrame;
        await files.WaitForReadAsync();
        await files.ReleaseReadAsync(missing: true);

        await UiTestHost.WaitForAsync(() => stack.GetVisualDescendants().OfType<TextBlock>().Any(text =>
            ReferenceEquals(text.DataContext, callerFrame) && text.Text == "Source unavailable" && text.IsEffectivelyVisible));
        Assert.Same(leaf, vm.SelectedDocument);
        Assert.Equal(2, leaf.CurrentExecutionLine);
        Assert.Same(callerFrame, runspace.SelectedCallStackFrame);
        Assert.Contains(runspace.DebuggerLocals, local => local.Name == "callerValue");
        Assert.DoesNotContain(vm.Documents, document => document.SourcePath == CallerPath);
        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
    }

    [AvaloniaTheory]
    [InlineData("frame")]
    [InlineData("tab")]
    [InlineData("stop")]
    [InlineData("runspace")]
    public async Task DelayedSourceReadDoesNotOverrideNewerNavigation(string change)
    {
        var files = new DelayedWorkspaceFiles(LeafPath);
        var sessions = new TestSessions();
        await using var shell = await LaunchAsync(sessions, files);
        var vm = shell.ViewModel;
        var starter = Assert.Single(vm.Documents);
        var runspace = Assert.Single(vm.Runspaces);
        var entry = await OpenEntryWithBreakpointsAsync(vm, sessions[runspace], 2, 3);

        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await files.WaitForReadAsync();
        Assert.True(runspace.IsDebuggerStopped);
        Assert.Same(entry, vm.SelectedDocument);
        Assert.DoesNotContain(vm.Documents, document => document.SourcePath == LeafPath);

        var expectedLine = entry.CaretLine;
        DocumentTabViewModel expectedDocument = entry;
        switch (change)
        {
            case "frame":
                runspace.SelectedCallStackFrame = runspace.CallStackFrames.Single(frame => frame.FrameInfo.ScriptPath == CallerPath);
                await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.SourcePath == CallerPath);
                expectedDocument = vm.SelectedDocument!;
                expectedLine = 3;
                break;
            case "tab":
                // Returning to the original tab must still supersede the read.
                vm.SelectedDocument = starter;
                vm.SelectedDocument = entry;
                break;
            case "stop":
                await vm.ContinueDebugCommand.ExecuteAsync(null);
                await UiTestHost.WaitForAsync(() => vm.SelectedDocument is { CurrentExecutionLine: 3 } document &&
                    document.SourcePath == LeafPath);
                expectedDocument = vm.SelectedDocument!;
                expectedLine = 3;
                break;
            case "runspace":
                await vm.NewRunspaceCommand.ExecuteAsync(null);
                Assert.NotSame(runspace, vm.SelectedRunspace);
                break;
        }

        await files.ReleaseReadAsync();
        Assert.Same(expectedDocument, vm.SelectedDocument);
        Assert.Equal(expectedLine, expectedDocument.CaretLine);
        if (change == "stop")
        {
            Assert.Equal(3, expectedDocument.CurrentExecutionLine);
        }
        else
        {
            Assert.DoesNotContain(vm.Documents, document => document.SourcePath == LeafPath);
        }

        await sessions[runspace].ResumeDebuggerAsync(DebugResumeActionKind.Stop, TestContext.Current.CancellationToken);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
    }

    [AvaloniaFact]
    public async Task BackgroundStopAndResumeDoNotChangeForegroundSourceOrMarker()
    {
        var sessions = new TestSessions();
        await using var shell = await LaunchAsync(sessions);
        var ct = TestContext.Current.CancellationToken;
        var vm = shell.ViewModel;
        var foreground = Assert.Single(vm.Runspaces);
        var entry = await OpenEntryWithBreakpointsAsync(vm, sessions[foreground], 2);

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var background = vm.SelectedRunspace!;
        await sessions[background].ToggleLineBreakpointAsync(LeafPath, 3, cancellationToken: ct);
        vm.SelectedRunspace = foreground;
        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument is { CurrentExecutionLine: 2 } document &&
            document.SourcePath == LeafPath);
        var leaf = vm.SelectedDocument!;

        vm.SelectedRunspace = background;
        vm.SelectedDocument = entry;
        var debug = vm.DebugDocumentCommand.ExecuteAsync(null);
        vm.SelectedRunspace = foreground;
        vm.SelectedDocument = entry;
        await debug;
        await UiTestHost.WaitForAsync(() => background.IsDebuggerStopped);
        Assert.Same(entry, vm.SelectedDocument);
        Assert.Equal(2, leaf.CurrentExecutionLine);

        await sessions[background].ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        await UiTestHost.WaitForAsync(() => !background.IsBusy);
        Assert.Same(entry, vm.SelectedDocument);
        Assert.Equal(2, leaf.CurrentExecutionLine);
        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !foreground.IsBusy && leaf.CurrentExecutionLine is null);
    }

    private static async Task<DocumentTabViewModel> OpenEntryWithBreakpointsAsync(
        MainWindowViewModel vm, IPowerShellSession session, params int[] lines)
    {
        var ct = TestContext.Current.CancellationToken;
        await vm.OpenDocumentFromPathAsync(EntryPath, ct);
        foreach (var line in lines)
        {
            Assert.NotNull(await session.ToggleLineBreakpointAsync(LeafPath, line, cancellationToken: ct));
        }

        return vm.SelectedDocument!;
    }

    private static Task<UiShellHandle> LaunchAsync(TestSessions sessions, IWorkspaceFileService? files = null) =>
        UiTestHost.LaunchMainWindowAsync(configureServices: services =>
        {
            services.AddSingleton<IPowerShellSessionManager>(_ => sessions);
            if (files is not null)
            {
                services.AddSingleton(files);
            }
        });

    private sealed class TestSessions : IPowerShellSessionManager
    {
        private readonly PowerShellSessionManager _manager = new(new PowerShellAnalyzer.Application.Services.ObjectInspectionService());
        private readonly Dictionary<string, IPowerShellSession> _sessions = [];

        public IPowerShellSession this[RunspaceTabViewModel runspace] => _sessions[runspace.Name];

        public async Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken = default) =>
            _sessions[name] = await _manager.CreateSessionAsync(name, cancellationToken);

        public ValueTask DisposeAsync() => _manager.DisposeAsync();
    }

    private sealed class DelayedWorkspaceFiles(string pathToDelay, int skipReads = 0) : IWorkspaceFileService
    {
        private readonly WorkspaceFileService _files = new();
        private readonly TaskCompletionSource _readStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<string> _delayedRead = new();
        private int _reads;

        public Task WaitForReadAsync() => _readStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        public async Task ReleaseReadAsync(bool missing = false, string? overrideText = null)
        {
            if (missing)
            {
                await Task.Run(() => _delayedRead.SetException(new FileNotFoundException(null, pathToDelay)));
            }
            else
            {
                var text = overrideText ?? await _files.ReadAllTextAsync(pathToDelay, TestContext.Current.CancellationToken);
                await Task.Run(() => _delayedRead.SetResult(text));
            }

            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        }

        public Task<string> ReadAllTextAsync(string filePath, CancellationToken cancellationToken = default)
        {
            if (filePath == pathToDelay && Interlocked.Increment(ref _reads) == skipReads + 1)
            {
                _readStarted.SetResult();
                return _delayedRead.Task;
            }

            return _files.ReadAllTextAsync(filePath, cancellationToken);
        }

        public Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string directoryPath, CancellationToken cancellationToken = default) =>
            _files.GetEntriesAsync(directoryPath, cancellationToken);

        public Task WriteAllTextAsync(string filePath, string content, CancellationToken cancellationToken = default) =>
            _files.WriteAllTextAsync(filePath, content, cancellationToken);

        public Task<WorkspaceFileWriteResult> WriteExistingTextIfUnchangedAsync(string filePath, string expectedText, string content,
            CancellationToken cancellationToken = default) => _files.WriteExistingTextIfUnchangedAsync(filePath, expectedText, content, cancellationToken);

        public Task CreateNewTextAsync(string filePath, string content, CancellationToken cancellationToken = default) =>
            _files.CreateNewTextAsync(filePath, content, cancellationToken);
    }
}
