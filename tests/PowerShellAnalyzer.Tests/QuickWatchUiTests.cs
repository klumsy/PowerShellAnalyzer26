using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class QuickWatchUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MenuAndShortcutEvaluateOnlyOnRequestAndPinTheCallerResultWithoutRerunning(bool useKeyboard)
    {
        using var fixture = new QuickWatchFixture();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(fixture.DirectoryPath);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var menu = shell.Window.FindControl<MenuItem>("QuickWatchMenuItem")!;
        await vm.OpenDocumentFromPathAsync(fixture.ScriptPath, TestContext.Current.CancellationToken);
        var document = vm.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
        Assert.True(editor.TextArea.Focus());
        Assert.False(menu.IsEnabled);
        Press(shell.Window, Key.F9, PhysicalKey.F9, RawInputModifiers.Shift);
        Assert.Null(vm.QuickWatch);
        Assert.Empty(document.BreakpointLines);

        await PauseInInnerAsync(shell.Window, runspace, document, editor);
        Assert.True(menu.IsEnabled);

        editor.CaretOffset = document.Text.IndexOf("Output $innerValue", StringComparison.Ordinal) + "Output $innerValue".Length;
        Press(shell.Window, Key.F9, PhysicalKey.F9, RawInputModifiers.Shift);
        var fromCaret = GetQuickWatchWindow(shell);
        await GetFocusedInputAsync(fromCaret, "$innerValue");
        Assert.Null(vm.QuickWatch!.Result);
        Assert.False(fromCaret.FindControl<Button>("PinQuickWatchButton")!.IsEffectivelyEnabled);
        Assert.Equal(new[] { 8 }, document.BreakpointLines);
        Press(fromCaret, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !fromCaret.IsVisible && editor.TextArea.IsFocused);

        runspace.SelectedCallStackFrame = runspace.CallStackFrames.Single(frame => frame.FrameInfo.Locals.Any(local => local.Name == "callerValue"));
        var debugMenu = Assert.IsType<MenuItem>(menu.Parent);
        Click(shell.Window, debugMenu);
        await UiTestHost.WaitForAsync(() => debugMenu.IsSubMenuOpen && menu.IsEffectivelyVisible && menu.Bounds.Width > 0);
        Click(TopLevel.GetTopLevel(menu)!, menu);
        var fromMenu = GetQuickWatchWindow(shell);
        var expression = await GetFocusedInputAsync(fromMenu, string.Empty);
        var quickWatch = Assert.IsType<QuickWatchViewModel>(vm.QuickWatch);
        Assert.Contains(runspace.SelectedCallStackFrame.Summary, quickWatch.ScopeText, StringComparison.Ordinal);

        var transcript = runspace.ConsoleTranscript;
        var results = runspace.ResultRows.ToArray();
        const string error = "$(throw 'quick-private-error')";
        fromMenu.KeyTextInput("$(");
        Press(fromMenu, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
        Assert.Contains('\n', expression.Text!);
        Assert.Null(quickWatch.Result);
        expression.SelectAll();
        fromMenu.KeyTextInput(error);
        Assert.Equal(error, expression.Text);
        Press(fromMenu, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => quickWatch.Result?.EvaluationState == DebuggerWatchEvaluationState.Error);
        Assert.Contains("quick-private-error", fromMenu.FindControl<TextBox>("QuickWatchResult")!.Text, StringComparison.Ordinal);
        Assert.False(fromMenu.FindControl<Button>("PinQuickWatchButton")!.IsEffectivelyEnabled);
        Press(fromMenu, Key.Escape, PhysicalKey.Escape);
        Assert.Null(vm.QuickWatch);

        const string candidate = """$($global:psaQuickWatchCalls++; $Host.UI.WriteLine('quick-private-host'); Write-Warning 'quick-private-warning'; "$callerValue/$global:psaQuickWatchCalls")""";
        Click(shell.Window, shell.Window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!);
        Assert.True(editor.TextArea.Focus());
        editor.Select(document.Text.IndexOf(candidate, StringComparison.Ordinal), candidate.Length);
        Press(shell.Window, Key.F9, PhysicalKey.F9, RawInputModifiers.Shift);
        var fromSelection = GetQuickWatchWindow(shell);
        await GetFocusedInputAsync(fromSelection, candidate);
        Assert.Null(vm.QuickWatch!.Result);
        Assert.Empty(runspace.WatchEntries);

        Press(fromSelection, Key.Enter, PhysicalKey.Enter);
        var pin = fromSelection.FindControl<Button>("PinQuickWatchButton")!;
        await UiTestHost.WaitForAsync(() => pin.IsEffectivelyEnabled);
        Assert.Equal("caller-value/1", fromSelection.FindControl<TextBox>("QuickWatchResult")!.Text);
        Assert.Empty(runspace.WatchEntries);
        Assert.Equal(transcript, runspace.ConsoleTranscript);
        Assert.Equal(results, runspace.ResultRows.ToArray());
        Assert.False(editor.TextArea.IsFocused);
        if (useKeyboard)
        {
            for (var i = 0; i < 5 && !pin.IsFocused; i++)
            {
                Press(fromSelection, Key.Tab, PhysicalKey.Tab);
            }

            Assert.True(pin.IsFocused);
            Press(fromSelection, Key.Enter, PhysicalKey.Enter);
        }
        else
        {
            Click(fromSelection, pin);
        }

        Assert.False(fromSelection.IsVisible);
        await UiTestHost.WaitForAsync(() => editor.TextArea.IsFocused);
        var pinned = Assert.Single(runspace.PinnedWatchEntries);
        Assert.Same(pinned, Assert.Single(runspace.WatchEntries));
        Assert.Equal(candidate, pinned.Expression);
        Assert.Equal("caller-value/1", pinned.DisplayValue);
        Assert.Equal(runspace.SelectedCallStackFrame.Index, pinned.LastUpdatedFrameIndex);
        Assert.Equal(transcript, runspace.ConsoleTranscript);
        Assert.Equal(results, runspace.ResultRows.ToArray());
        Assert.Null(vm.QuickWatch);

        if (useKeyboard)
        {
            var debugger = shell.Window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
            var pinnedList = debugger.FindControl<ListBox>("PinnedWatchList")!;
            var scroll = debugger.FindControl<ScrollViewer>("DebuggerDetailsScrollViewer")!;
            pinnedList.BringIntoView();
            await UiTestHost.WaitForAsync(() => IsInViewport(pinnedList, scroll));
            Assert.True(editor.TextArea.IsFocused);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debugger-quick-watch-after-pin.png", shell.ContentRoot)));
        }

        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        Assert.Contains("calls=1", runspace.ResultRows);
        Assert.DoesNotContain("quick-private", runspace.ConsoleTranscript, StringComparison.Ordinal);
        Assert.False(menu.IsEnabled);
    }

    [AvaloniaTheory]
    [InlineData("stop")]
    [InlineData("runspace")]
    [InlineData("document")]
    public async Task PinDoesNotStealFocusWhenTheContextChangesBeforeRestoration(string change)
    {
        using var fixture = new QuickWatchFixture();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(fixture.DirectoryPath);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var otherDocument = Assert.Single(vm.Documents);
        RunspaceTabViewModel? otherRunspace = null;
        if (change == "runspace")
        {
            await vm.NewRunspaceCommand.ExecuteAsync(null);
            otherRunspace = vm.SelectedRunspace;
            vm.SelectedRunspace = runspace;
        }

        await vm.OpenDocumentFromPathAsync(fixture.ScriptPath, TestContext.Current.CancellationToken);
        var document = vm.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
        Assert.True(editor.TextArea.Focus());
        await PauseInInnerAsync(shell.Window, runspace, document, editor);

        editor.CaretOffset += "Write-Output ".Length;
        Press(shell.Window, Key.F9, PhysicalKey.F9, RawInputModifiers.Shift);
        var window = GetQuickWatchWindow(shell);
        await GetFocusedInputAsync(window, "$innerValue");
        Press(window, Key.Enter, PhysicalKey.Enter);
        var pin = window.FindControl<Button>("PinQuickWatchButton")!;
        await UiTestHost.WaitForAsync(() => pin.IsEffectivelyEnabled);

        Task? stop = null;
        var commandBox = UiTestHost.FindRequiredDescendant<TextBox>(shell.Window, "CommandBox");
        window.Closed += (_, _) =>
        {
            // Change context after Quick Watch posts the restore, but before the dispatcher runs it.
            switch (change)
            {
                case "stop":
                    stop = vm.StopCommand.ExecuteAsync(null);
                    break;
                case "runspace":
                    vm.SelectedRunspace = otherRunspace;
                    break;
                case "document":
                    vm.SelectedDocument = otherDocument;
                    break;
            }

            Assert.True(commandBox.Focus());
        };
        Click(window, pin);
        Assert.False(window.IsVisible);
        Assert.Single(runspace.PinnedWatchEntries);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.True(commandBox.IsFocused);

        vm.SelectedRunspace = runspace;
        await (stop ?? vm.ContinueDebugCommand.ExecuteAsync(null));
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
    }

    [AvaloniaFact]
    public async Task WatchEditFocusesAndSelectsDraftAcrossRowChangesAndEscapeCancels()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var first = new DebuggerWatchEntryViewModel("$first");
        var second = new DebuggerWatchEntryViewModel("$second");
        runspace.WatchEntries.Add(first);
        runspace.WatchEntries.Add(second);
        vm.TogglePinWatchEntryCommand.Execute(first);
        Click(shell.Window, shell.Window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!);
        var debugger = shell.Window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var watchInput = debugger.FindControl<TextBox>("WatchExpressionInputBox")!;
        var grid = debugger.FindControl<DataGrid>("WatchList")!;
        await UiTestHost.WaitForAsync(() => WatchButtons().Count() == 2);

        var actions = WatchButtons().Single(button => ReferenceEquals(button.DataContext, first));
        var flyout = Assert.IsType<MenuFlyout>(actions.Flyout);
        actions.BringIntoView();
        var details = debugger.FindControl<ScrollViewer>("DebuggerDetailsScrollViewer")!;
        await UiTestHost.WaitForAsync(() => IsInViewport(actions, details));
        Click(shell.Window, actions);
        await UiTestHost.WaitForAsync(() => flyout.IsOpen);
        var edit = flyout.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Edit Watch"));
        await UiTestHost.WaitForAsync(() => TopLevel.GetTopLevel(edit) is not null && edit.Bounds.Width > 0);
        Assert.True(edit.IsEffectivelyEnabled);
        var popup = TopLevel.GetTopLevel(edit)!;
        Click(popup, edit);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen);
        Assert.Same(first, runspace.EditingWatchEntry);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.True(watchInput.IsFocused && watchInput.SelectedText == first.Expression,
            $"Focus is {shell.Window.FocusManager?.GetFocusedElement()}; input text is '{watchInput.Text}', selection is '{watchInput.SelectedText}'.");
        shell.Window.KeyTextInput("$discarded");
        Assert.Equal("$discarded", runspace.WatchExpressionInput);

        var secondRow = grid.GetVisualDescendants().OfType<DataGridRow>().Single(row => ReferenceEquals(row.DataContext, second));
        Click(shell.Window, secondRow, new Point(20, secondRow.Bounds.Height / 2));
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedWatchEntry, second));
        Assert.Same(first, runspace.EditingWatchEntry);
        Assert.Equal("$discarded", runspace.WatchExpressionInput);

        Click(shell.Window, watchInput);
        Press(shell.Window, Key.Escape, PhysicalKey.Escape);
        Assert.Null(runspace.EditingWatchEntry);
        Assert.Empty(runspace.WatchExpressionInput);
        Assert.Equal("$first", first.Expression);
        Assert.Equal("$second", second.Expression);

        var pinnedActions = UiTestHost.FindRequiredDescendant<Button>(debugger, "PinnedWatchActionsButton");
        pinnedActions.BringIntoView();
        await UiTestHost.WaitForAsync(() => IsInViewport(pinnedActions, details));
        Click(shell.Window, pinnedActions);
        var pinnedFlyout = Assert.IsType<MenuFlyout>(pinnedActions.Flyout);
        var pinnedEdit = pinnedFlyout.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Edit Watch"));
        await UiTestHost.WaitForAsync(() => pinnedFlyout.IsOpen && TopLevel.GetTopLevel(pinnedEdit) is not null && pinnedEdit.Bounds.Width > 0);
        Click(TopLevel.GetTopLevel(pinnedEdit)!, pinnedEdit);
        await UiTestHost.WaitForAsync(() => watchInput.IsFocused && watchInput.SelectedText == "$first");
        shell.Window.KeyTextInput("$updated");
        Press(shell.Window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => first.Expression == "$updated");
        Assert.Same(first, Assert.Single(runspace.PinnedWatchEntries));
        Assert.Equal("$second", second.Expression);
        Assert.Null(runspace.EditingWatchEntry);
        Assert.Empty(runspace.WatchExpressionInput);

        IEnumerable<Button> WatchButtons() => grid.GetVisualDescendants().OfType<Button>()
            .Where(button => button.Name == "WatchRowActionsButton" && button.Bounds.Width > 0);
    }

    private static QuickWatchWindow GetQuickWatchWindow(UiShellHandle shell) =>
        Assert.Single(shell.Window.OwnedWindows.OfType<QuickWatchWindow>());

    private static async Task PauseInInnerAsync(
        MainWindow window, RunspaceTabViewModel runspace, DocumentTabViewModel document, TextEditor editor)
    {
        editor.CaretOffset = document.Text.IndexOf("Write-Output $innerValue", StringComparison.Ordinal);
        Press(window, Key.F9, PhysicalKey.F9);
        await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(8));
        Press(window, Key.F5, PhysicalKey.F5);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 8);
    }

    private static async Task<TextBox> GetFocusedInputAsync(QuickWatchWindow window, string expected)
    {
        var input = window.FindControl<TextBox>("QuickWatchExpressionInput")!;
        await UiTestHost.WaitForAsync(() => input.IsFocused && input.Text == expected && input.SelectedText == expected);
        return input;
    }

    private static void Click(TopLevel root, Control target, Point? local = null)
    {
        var position = target.TranslatePoint(local ?? new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), root);
        Assert.True(position.HasValue, $"Could not locate {target} relative to {root}");
        root.MouseDown(position.Value, MouseButton.Left);
        root.MouseUp(position.Value, MouseButton.Left);
    }

    private static bool IsInViewport(Control control, ScrollViewer scroll) =>
        control.TranslatePoint(default, scroll) is { } position &&
        position.Y >= 0 && position.Y + control.Bounds.Height <= scroll.Bounds.Height;

    private static void Press(TopLevel window, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None) =>
        window.KeyPress(key, modifiers, physicalKey, null);

    private sealed class QuickWatchFixture : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-quick-watch-");

        public QuickWatchFixture()
        {
            File.WriteAllText(ScriptPath, """"
                $global:psaQuickWatchCalls = 0
                function Invoke-Caller {
                    $callerValue = 'caller-value'
                    Invoke-Inner
                }
                function Invoke-Inner {
                    $innerValue = 'inner-value'
                    Write-Output $innerValue
                }
                Invoke-Caller
                Write-Output "calls=$global:psaQuickWatchCalls"
                # $($global:psaQuickWatchCalls++; $Host.UI.WriteLine('quick-private-host'); Write-Warning 'quick-private-warning'; "$callerValue/$global:psaQuickWatchCalls")
                """");
        }

        public string DirectoryPath => _directory.FullName;
        public string ScriptPath => Path.Combine(DirectoryPath, "quick-watch.ps1");
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
