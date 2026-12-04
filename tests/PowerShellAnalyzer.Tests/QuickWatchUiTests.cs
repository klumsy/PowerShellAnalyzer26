using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class QuickWatchUiTests
{
    [AvaloniaFact]
    public async Task WatchPickersCompleteTheSelectedFrameWithoutRunningDraftsOrCompleters()
    {
        using var fixture = new QuickWatchFixture(completionProbe: true);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(fixture.DirectoryPath);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var (popup, quickWatch) = await OpenAtInnerStopAsync(shell, fixture);
        popup.Width = popup.MinWidth;
        var input = await GetFocusedInputAsync(popup, string.Empty);
        var stop = runspace.CurrentDebuggerStop!;
        var token = TestContext.Current.CancellationToken;
        var transcript = runspace.ConsoleTranscript;
        var picker = popup.FindControl<WatchCompletionPicker>("QuickWatchCompletion")!;
        var suggestions = picker.FindControl<Popup>("WatchSuggestions")!;
        var list = picker.FindControl<ListBox>("WatchSuggestionList")!;

        input.Text = "$innerValue.LenOld -gt 1";
        input.CaretIndex = "$innerValue.Len".Length;
        Press(popup, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => suggestions.IsOpen && list.Bounds.Width > 0);
        Assert.Equal("Length", Assert.IsType<CompletionSuggestionViewModel>(Assert.Single(list.Items)).DisplayText);
        Assert.True(input.IsFocused);
        Assert.True(list.TranslatePoint(default, popup) is { X: >= 0 } position && position.X + list.Bounds.Width <= popup.ClientSize.Width + 1);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(popup, "quick-watch-completion-400.png", shell.ContentRoot)));
        Press(popup, Key.Enter, PhysicalKey.Enter);
        Assert.False(suggestions.IsOpen);
        Assert.Equal("$innerValue.Length -gt 1", quickWatch.Expression);
        Assert.Null(quickWatch.Result);
        Press(popup, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => quickWatch.Result?.DisplayValue == "True");
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Press(popup, Key.Escape, PhysicalKey.Escape);

        var caller = Assert.Single(runspace.CallStackFrames, frame => frame.FunctionName == "Invoke-Caller");
        var allLocals = await runspace.Session.CompletePausedWatchAsync(stop, caller.Index, "$", 1, token);
        Assert.Contains(allLocals, row => row.CompletionText == "$callerValue");
        Assert.DoesNotContain(allLocals, row => row.CompletionText == "$innerValue");
        foreach (var draft in new[] { "# $callerV", "'$callerV'", "$($global:psaQuickWatchCalls++; $callerValue).Len" })
            Assert.Empty(await runspace.Session.CompletePausedWatchAsync(stop, caller.Index, draft, draft.Length, token));

        var window = shell.Window;
        window.SetInspectorPaneWidth(250);
        Click(window, window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!);
        runspace.SelectedCallStackFrame = caller;
        var debugger = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var watch = debugger.FindControl<TextBox>("WatchExpressionInputBox")!;
        var watchPicker = debugger.FindControl<WatchCompletionPicker>("DebuggerWatchCompletion")!;
        var watchSuggestions = watchPicker.FindControl<Popup>("WatchSuggestions")!;
        watch.BringIntoView();
        Assert.True(watch.Focus());
        const string keyPrefix = "$callerMap['sta";
        watch.Text = keyPrefix + "Old']";
        watch.CaretIndex = keyPrefix.Length;
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => watchSuggestions.IsOpen);
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal("$callerMap['station''s name']", runspace.WatchExpressionInput);
        Assert.Empty(runspace.WatchEntries);
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => runspace.WatchEntries.SingleOrDefault()?.DisplayValue == "Harbor");
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.Equal(transcript, runspace.ConsoleTranscript);

        watch.Text = "$callerV";
        watch.CaretIndex = watch.Text.Length;
        Assert.True(watch.Focus());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => watchSuggestions.IsOpen);
        runspace.SelectedCallStackFrame = runspace.CallStackFrames[0];
        await UiTestHost.WaitForAsync(() => !watchSuggestions.IsOpen);
        Assert.Equal("$callerV", runspace.WatchExpressionInput);
        await shell.ViewModel.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        Assert.Contains("calls=0", runspace.ResultRows);
        Assert.Empty(await runspace.Session.CompletePausedWatchAsync(stop, caller.Index, "$callerV", "$callerV".Length, token));
    }

    [AvaloniaFact]
    public async Task CancelEvalInterruptsTheRealPipelineAndAllowsAnotherEvaluationAtTheSameStop()
    {
        using var fixture = new QuickWatchFixture();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(fixture.DirectoryPath);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var (popup, watch) = await OpenAtInnerStopAsync(shell, fixture);
        popup.Width = popup.MinWidth;
        popup.Height = popup.MinHeight;
        var stop = runspace.CurrentDebuggerStop;
        var rows = runspace.ResultRows.ToArray();
        var transcript = runspace.ConsoleTranscript;
        var started = Path.Combine(fixture.DirectoryPath, "started");
        var afterSleep = Path.Combine(fixture.DirectoryPath, "finished");
        var input = await GetFocusedInputAsync(popup, string.Empty);
        popup.KeyTextInput("""
            $(Set-Content "$watchProbe/started" 'running';
              Start-Sleep -Seconds 15;
              Set-Content "$watchProbe/finished" 'done';
              $innerValue)
            """);
        Press(popup, Key.Enter, PhysicalKey.Enter);

        var cancel = popup.FindControl<Button>("EvaluateQuickWatchButton")!;
        await UiTestHost.WaitForAsync(() => File.Exists(started) && Equals(cancel.Content, "Cancel Eval") && cancel.IsEffectivelyEnabled);
        Assert.True(input.IsReadOnly);
        Assert.False(shell.ViewModel.StepOverCommand.CanExecute(null));
        Assert.False(shell.ViewModel.ContinueDebugCommand.CanExecute(null));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(popup, "debugger-quick-watch-cancel-eval-400.png", shell.ContentRoot)));
        Click(popup, cancel);
        await watch.EvaluateCommand.ExecutionTask!.WaitAsync(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);
        Assert.Equal(DebuggerWatchEvaluationState.Canceled, watch.Result?.EvaluationState);
        Assert.Equal("<evaluation canceled>", watch.Result?.DisplayValue);
        Assert.False(File.Exists(afterSleep));
        Assert.False(watch.PinCommand.CanExecute(null));
        Assert.False(runspace.IsPausedWatchActive);
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.Equal(rows, runspace.ResultRows.ToArray());
        Assert.Equal(transcript, runspace.ConsoleTranscript);
        Assert.Empty(runspace.WatchEntries);
        Assert.True(shell.ViewModel.ContinueDebugCommand.CanExecute(null));
        Assert.Equal("Evaluate", cancel.Content);

        await UiTestHost.WaitForAsync(() => !input.IsReadOnly);
        Assert.True(input.Focus());
        input.SelectAll();
        popup.KeyTextInput("$innerValue");
        Press(popup, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => watch.Result?.DisplayValue == "inner-value" && watch.PinCommand.CanExecute(null));
        Click(popup, popup.FindControl<Button>("PinQuickWatchButton")!);
        Assert.Equal("inner-value", Assert.Single(runspace.PinnedWatchEntries).DisplayValue);
        Assert.Null(shell.ViewModel.QuickWatch);
        Assert.Same(stop, runspace.CurrentDebuggerStop);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DismissalKeepsTheOriginalStopReservedUntilBlockedManagedCodeReturns(bool switchRunspace)
    {
        using var fixture = new QuickWatchFixture();
        using var gate = new DebuggerPauseTestGate();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(fixture.DirectoryPath);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var (popup, watch) = await OpenAtInnerStopAsync(shell, fixture);
        var stop = runspace.CurrentDebuggerStop!;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
        await GetFocusedInputAsync(popup, string.Empty);
        popup.KeyTextInput($"$({gate.Call}; 42)");
        Press(popup, Key.Enter, PhysicalKey.Enter);
        var task = watch.EvaluateCommand.ExecutionTask!;
        try
        {
            await gate.Entered.WaitAsync(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);
            var request = Assert.IsType<RunspaceTabViewModel.ActiveWatchEvaluation>(runspace.PausedWatchEvaluation);
            if (switchRunspace)
            {
                await vm.NewRunspaceCommand.ExecuteAsync(null);
                Assert.NotSame(runspace, vm.SelectedRunspace);
            }
            else
            {
                Press(popup, Key.Escape, PhysicalKey.Escape);
            }
            await UiTestHost.WaitForAsync(() => vm.QuickWatch is null && request.InterruptAccepted);
            Assert.Empty(shell.Window.OwnedWindows.OfType<QuickWatchWindow>());
            Assert.False(vm.CanOpenQuickWatch);
            Assert.False(vm.StepOverCommand.CanExecute(null));
            Assert.False(await runspace.Session.TryResumeDebuggerAsync(DebugResumeActionKind.StepOver, stop.StopId));
            if (switchRunspace)
            {
                var other = vm.SelectedRunspace!;
                Assert.False(other.IsPausedWatchActive);
                other.CommandText = "'the second runspace still runs'";
                await vm.RunCommandCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);
                await UiTestHost.WaitForAsync(() => other.ResultRows.Contains("the second runspace still runs"), timeoutMs: 3000);
                vm.SelectedRunspace = runspace;
            }
            else
            {
                await UiTestHost.WaitForAsync(() => editor.TextArea.IsKeyboardFocusWithin);
            }
            Assert.False(vm.StepOverCommand.CanExecute(null));
            Press(shell.Window, Key.F10, PhysicalKey.F10);
            Assert.Same(stop, runspace.CurrentDebuggerStop);
            Assert.Same(request, runspace.PausedWatchEvaluation);
            Assert.False(task.IsCompleted);
        }
        finally
        {
            gate.Release();
        }

        await task.WaitAsync(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.False(runspace.IsPausedWatchActive);
        Assert.True(vm.CanOpenQuickWatch);
        Assert.True(vm.StepOverCommand.CanExecute(null));
        Assert.Empty(runspace.WatchEntries);
        Assert.Null(watch.Result);
    }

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
            await UiTestHost.WaitForAsync(() => VisiblePinnedRow(pinnedList, scroll, pinned) is not null);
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
    [InlineData("hidden")]
    [InlineData("properties")]
    [InlineData("debugger")]
    [InlineData("collapsed")]
    public async Task PinRevealsTheRealRowAtMinimumSizeOnlyWhenDebuggerIsShown(string initialPane)
    {
        using var fixture = new QuickWatchFixture();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(fixture.DirectoryPath);
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        await vm.OpenDocumentFromPathAsync(fixture.ScriptPath, TestContext.Current.CancellationToken);
        var document = vm.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        Assert.True(editor.TextArea.Focus());
        await PauseInInnerAsync(window, runspace, document, editor);
        Assert.Equal(700, window.ClientSize.Width);
        Assert.Equal(560, window.ClientSize.Height);

        const string expression = "$($global:psaQuickWatchCalls++; $innerValue)";
        var debuggerShown = initialPane is "debugger" or "collapsed";
        DebuggerWatchEntryViewModel? existingPin = null;
        for (var i = 0; i < 12; i++)
        {
            var isExistingCapture = debuggerShown && i == 11;
            var existing = new DebuggerWatchEntryViewModel(isExistingCapture ? expression : $"$prior{i:D2}")
                { DisplayValue = $"Earlier capture {i:D2}" };
            runspace.WatchEntries.Add(existing);
            vm.TogglePinWatchEntryCommand.Execute(existing);
            if (isExistingCapture)
            {
                existingPin = existing;
            }
        }
        runspace.SelectedWatchEntry = runspace.PinnedWatchEntries[0];
        var previousSelection = runspace.SelectedWatchEntry;
        var previousTarget = runspace.InspectedTarget;
        var debugger = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var details = debugger.FindControl<ScrollViewer>("DebuggerDetailsScrollViewer")!;
        var list = debugger.FindControl<ListBox>("PinnedWatchList")!;
        var showPin = window.FindControl<Button>("ShowQuickWatchPinButton")!;
        if (debuggerShown)
        {
            Click(window, window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!);
            await UiTestHost.WaitForAsync(() => debugger.IsEffectivelyVisible && details.Bounds.Height > 0);
            details.Offset = default;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Null(VisiblePinnedRow(list, details, existingPin!));
            if (initialPane == "collapsed")
            {
                runspace.IsDebuggerPinnedWatchesExpanded = false;
                await UiTestHost.WaitForAsync(() => !list.IsEffectivelyVisible);
            }
        }
        else if (initialPane == "hidden")
        {
            vm.IsPropertyPaneVisible = false;
            Assert.False(debugger.IsEffectivelyVisible);
        }
        else
        {
            Click(window, window.FindControl<ToggleButton>("InspectorPropertiesModeButton")!);
            Assert.False(debugger.IsEffectivelyVisible);
        }

        Assert.True(editor.TextArea.Focus());
        var caret = editor.CaretOffset;
        var transcript = runspace.ConsoleTranscript;
        Press(window, Key.F9, PhysicalKey.F9, RawInputModifiers.Shift);
        var quickWatch = GetQuickWatchWindow(shell);
        await GetFocusedInputAsync(quickWatch, string.Empty);
        quickWatch.KeyTextInput(expression);
        Press(quickWatch, Key.Enter, PhysicalKey.Enter);
        var pin = quickWatch.FindControl<Button>("PinQuickWatchButton")!;
        await UiTestHost.WaitForAsync(() => pin.IsEffectivelyEnabled);
        Click(quickWatch, pin);
        await UiTestHost.WaitForAsync(() => !quickWatch.IsVisible && editor.TextArea.IsFocused);
        var pinned = runspace.PinnedWatchEntries.Last();
        if (existingPin is not null)
        {
            Assert.Same(existingPin, pinned);
        }
        Assert.Equal(expression, pinned.Expression);
        Assert.Equal("inner-value", pinned.DisplayValue);
        Assert.Equal(caret, editor.CaretOffset);
        Assert.Equal(transcript, runspace.ConsoleTranscript);

        if (!debuggerShown)
        {
            await UiTestHost.WaitForAsync(() => showPin.IsEffectivelyVisible && showPin.Bounds.Width > 0);
            Assert.False(debugger.IsEffectivelyVisible);
            Assert.Equal(initialPane == "properties", vm.IsPropertyPaneVisible);
            Assert.True(editor.TextArea.IsFocused);
            if (initialPane == "hidden")
            {
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-quick-watch-pin-action-700.png", shell.ContentRoot)));
                Assert.True(showPin.Focus());
                Press(window, Key.Enter, PhysicalKey.Enter);
            }
            else
            {
                Click(window, showPin);
            }
        }

        await UiTestHost.WaitForAsync(() => debugger.IsEffectivelyVisible && VisiblePinnedRow(list, details, pinned) is not null &&
            !showPin.IsVisible);
        Assert.False(showPin.IsVisible);
        Assert.True(runspace.IsDebuggerPinnedWatchesExpanded);
        Assert.Same(previousSelection, runspace.SelectedWatchEntry);
        Assert.Same(previousTarget, runspace.InspectedTarget);
        Assert.True(editor.TextArea.IsFocused);
        if (initialPane == "debugger")
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-quick-watch-pin-revealed-700.png", shell.ContentRoot)));
        }

        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        Assert.Contains("calls=1", runspace.ResultRows);
    }

    [AvaloniaTheory]
    [InlineData("stop")]
    [InlineData("runspace")]
    [InlineData("frame")]
    [InlineData("hidden-frame")]
    [InlineData("unpin")]
    [InlineData("document")]
    public async Task PinDoesNotStealFocusWhenTheContextChangesBeforeRestoration(string change)
    {
        using var fixture = new QuickWatchFixture();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(fixture.DirectoryPath);
        shell.Window.Width = shell.Window.MinWidth;
        shell.Window.Height = shell.Window.MinHeight;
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

        var debugger = shell.Window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var details = debugger.FindControl<ScrollViewer>("DebuggerDetailsScrollViewer")!;
        var showPin = shell.Window.FindControl<Button>("ShowQuickWatchPinButton")!;
        var pinnedRowScrolls = 0;
        details.AddHandler(Control.RequestBringIntoViewEvent, (_, args) =>
        {
            if (args.Source is ListBoxItem { DataContext: DebuggerWatchEntryViewModel })
            {
                pinnedRowScrolls++;
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        if (change != "hidden-frame")
        {
            Click(shell.Window, shell.Window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!);
            await UiTestHost.WaitForAsync(() => debugger.IsEffectivelyVisible && details.Bounds.Height > 0);
        }
        else
        {
            Click(shell.Window, shell.Window.FindControl<ToggleButton>("InspectorPropertiesModeButton")!);
            Assert.False(debugger.IsEffectivelyVisible);
        }
        Assert.True(editor.TextArea.Focus());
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
            // Change context after Quick Watch posts the reveal and restore, but before either runs.
            switch (change)
            {
                case "stop":
                    stop = vm.StopCommand.ExecuteAsync(null);
                    break;
                case "runspace":
                    vm.SelectedRunspace = otherRunspace;
                    break;
                case "frame":
                case "hidden-frame":
                    if (change == "hidden-frame")
                    {
                        Assert.True(showPin.IsVisible);
                    }
                    runspace.SelectedCallStackFrame = runspace.CallStackFrames.Single(
                        frame => frame.FrameInfo.Locals.Any(local => local.Name == "callerValue"));
                    break;
                case "unpin":
                    vm.TogglePinWatchEntryCommand.Execute(Assert.Single(runspace.PinnedWatchEntries));
                    break;
                case "document":
                    vm.SelectedDocument = otherDocument;
                    break;
            }

            Assert.True(commandBox.Focus());
        };
        Click(window, pin);
        Assert.False(window.IsVisible);
        if (change != "unpin")
        {
            Assert.Single(runspace.PinnedWatchEntries);
        }
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.True(commandBox.IsFocused);
        Assert.Equal(change == "document", pinnedRowScrolls > 0);
        Assert.False(showPin.IsVisible);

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
        var debugger = await OpenIdleWatchPaneAsync(shell.Window, runspace);
        var first = new DebuggerWatchEntryViewModel("$first");
        var second = new DebuggerWatchEntryViewModel("$second");
        runspace.WatchEntries.Add(first);
        runspace.WatchEntries.Add(second);
        vm.TogglePinWatchEntryCommand.Execute(first);
        var watchInput = debugger.FindControl<TextBox>("WatchExpressionInputBox")!;
        var grid = debugger.FindControl<DataGrid>("WatchList")!;
        await UiTestHost.WaitForAsync(() => WatchButtons().Count() == 2);

        var actions = WatchButtons().Single(button => ReferenceEquals(button.DataContext, first));
        var details = debugger.FindControl<ScrollViewer>("DebuggerDetailsScrollViewer")!;
        await ClickEditWatchAsync(shell.Window, actions, details);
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
        await ClickEditWatchAsync(shell.Window, pinnedActions, details);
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

    [AvaloniaFact]
    public async Task PinnedWatchEditRestoresTheRowDraftAndCaretBeforeEnterCommits()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.SetInspectorPaneWidth(220);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var debugger = await OpenIdleWatchPaneAsync(window, runspace);
        const string original = "$reading";
        const string draft = "$reading + 42";
        var entry = new DebuggerWatchEntryViewModel(original);
        runspace.WatchEntries.Add(entry);
        shell.ViewModel.TogglePinWatchEntryCommand.Execute(entry);

        var pane = window.FindControl<Border>("InspectorPane")!;
        var input = debugger.FindControl<TextBox>("WatchExpressionInputBox")!;
        var details = debugger.FindControl<ScrollViewer>("DebuggerDetailsScrollViewer")!;
        var grid = debugger.FindControl<DataGrid>("WatchList")!;
        var pins = debugger.FindControl<ListBox>("PinnedWatchList")!;
        await UiTestHost.WaitForAsync(() => pane.Bounds.Width == 220 &&
            FindActions(grid, "WatchRowActionsButton") is not null &&
            FindActions(pins, "PinnedWatchActionsButton") is not null);

        await ClickEditWatchAsync(window, FindActions(grid, "WatchRowActionsButton")!, details);
        await UiTestHost.WaitForAsync(() => input.IsFocused && input.SelectedText == original);
        Assert.Same(entry, runspace.EditingWatchEntry);
        window.KeyTextInput(draft);
        Press(window, Key.Left, PhysicalKey.ArrowLeft);
        Assert.Equal(draft, input.Text);
        var caret = draft.Length - 1;
        Assert.Equal((caret, caret, caret), (input.CaretIndex, input.SelectionStart, input.SelectionEnd));

        await ClickEditWatchAsync(window, FindActions(pins, "PinnedWatchActionsButton")!, details);
        await UiTestHost.WaitForAsync(() => input.IsFocused && IsInViewport(input, details));
        Assert.Same(entry, runspace.EditingWatchEntry);
        Assert.Equal(original, entry.Expression);
        Assert.Equal(draft, runspace.WatchExpressionInput);
        Assert.Equal(draft, input.Text);
        Assert.Equal((caret, caret, caret), (input.CaretIndex, input.SelectionStart, input.SelectionEnd));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-watch-draft-restored-220.png", shell.ContentRoot)));

        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => entry.Expression == draft);
        Assert.Same(entry, Assert.Single(runspace.WatchEntries));
        Assert.Same(entry, Assert.Single(runspace.PinnedWatchEntries));
        Assert.Null(runspace.EditingWatchEntry);
        Assert.Empty(runspace.WatchExpressionInput);

        Button? FindActions(Control list, string name) => list.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(button => button.Name == name && ReferenceEquals(button.DataContext, entry) && button.Bounds.Width > 0);
    }

    private static async Task<DebuggerToolView> OpenIdleWatchPaneAsync(MainWindow window, RunspaceTabViewModel runspace)
    {
        var mode = window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!;
        var debugger = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        await UiTestHost.WaitForAsync(() => !runspace.IsStartingProfile && !runspace.IsBusy &&
            mode.IsEffectivelyEnabled && mode.IsEffectivelyVisible && mode.Bounds is { Width: > 0, Height: > 0 } &&
            mode.TranslatePoint(default, window) is not null);
        Click(window, mode);
        await UiTestHost.WaitForAsync(() => debugger.IsEffectivelyVisible && debugger.TranslatePoint(default, window) is not null);
        return debugger;
    }

    private static async Task ClickEditWatchAsync(MainWindow window, Button actions, ScrollViewer details)
    {
        actions.BringIntoView();
        await UiTestHost.WaitForAsync(() => IsInViewport(actions, details));
        var flyout = Assert.IsType<MenuFlyout>(actions.Flyout);
        Click(window, actions);
        var edit = Assert.Single(flyout.Items.OfType<MenuItem>(), item => item.Name == "EditWatchAction");
        await UiTestHost.WaitForAsync(() => flyout.IsOpen && TopLevel.GetTopLevel(edit) is not null && edit.Bounds.Width > 0);
        Assert.Equal("Edit Watch", edit.Header);
        Assert.True(edit.IsEffectivelyEnabled);
        Click(TopLevel.GetTopLevel(edit)!, edit);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen);
    }

    private static QuickWatchWindow GetQuickWatchWindow(UiShellHandle shell) =>
        Assert.Single(shell.Window.OwnedWindows.OfType<QuickWatchWindow>());

    private static async Task<(QuickWatchWindow Window, QuickWatchViewModel ViewModel)> OpenAtInnerStopAsync(
        UiShellHandle shell, QuickWatchFixture fixture)
    {
        var vm = shell.ViewModel;
        await vm.OpenDocumentFromPathAsync(fixture.ScriptPath, TestContext.Current.CancellationToken);
        var document = vm.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
        Assert.True(editor.TextArea.Focus());
        await PauseInInnerAsync(shell.Window, Assert.Single(vm.Runspaces), document, editor);
        editor.CaretOffset = document.Text.IndexOf("    Write-Output $innerValue", StringComparison.Ordinal);
        Press(shell.Window, Key.F9, PhysicalKey.F9, RawInputModifiers.Shift);
        return (GetQuickWatchWindow(shell), Assert.IsType<QuickWatchViewModel>(vm.QuickWatch));
    }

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

    private static ListBoxItem? VisiblePinnedRow(ListBox list, ScrollViewer details, DebuggerWatchEntryViewModel entry)
    {
        if (list.ContainerFromItem(entry) is not ListBoxItem row || !ReferenceEquals(row.DataContext, entry) ||
            list.Scroll is not ScrollViewer inner || row.Bounds.Height <= 0 ||
            row.TranslatePoint(default, inner) is not { } inList || inList.Y < 0 ||
            inList.Y + row.Bounds.Height > inner.Viewport.Height ||
            row.TranslatePoint(default, details) is not { } inDetails || inDetails.Y < 0 ||
            inDetails.Y + row.Bounds.Height > details.Viewport.Height)
        {
            return null;
        }
        return row;
    }

    private static void Press(TopLevel window, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None) =>
        window.KeyPress(key, modifiers, physicalKey, null);

    private sealed class QuickWatchFixture : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-quick-watch-");

        public QuickWatchFixture(bool completionProbe = false)
        {
            const string source = """"
                $global:psaQuickWatchCalls = 0; $watchProbe = $PSScriptRoot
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
                """";
            File.WriteAllText(ScriptPath, completionProbe ? source.Replace("$callerValue = 'caller-value'",
                "$callerValue = 'caller-value'; $callerMap = @{ \"station's name\" = 'Harbor' }", StringComparison.Ordinal)
                .Replace("$innerValue = 'inner-value'", "$innerValue = 'inner-value'; function TabExpansion2 { $global:psaQuickWatchCalls++; throw 'Unexpected completion' }",
                    StringComparison.Ordinal) : source);
        }

        public string DirectoryPath => _directory.FullName;
        public string ScriptPath => Path.Combine(DirectoryPath, "quick-watch.ps1");
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
