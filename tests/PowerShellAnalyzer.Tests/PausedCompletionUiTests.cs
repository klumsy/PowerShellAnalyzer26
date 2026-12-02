using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class PausedCompletionUiTests
{
    [AvaloniaFact]
    public async Task EscapeCancelsInFlightDebugConsoleCompletionWithoutChangingDraftOrStop()
    {
        using var gate = new PausedCompletionGate();
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        runspace.CommandText = gate.Script;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        await StartWithBreakpointAsync(vm, runspace);
        var stop = runspace.CurrentDebuggerStop;
        var (box, popup) = GetCommandControls(shell.Window);
        Assert.True(box.Focus());
        box.Text = PausedCompletionGate.Draft;
        box.CaretIndex = box.Text.Length;
        Press(shell.Window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        try
        {
            await gate.WaitUntilEnteredAsync(token).WaitAsync(TimeSpan.FromSeconds(5), token);
            Press(shell.Window, Key.Escape, PhysicalKey.Escape);
            // No edit, focus move, or second Ctrl+Space may be what retires the old request.
            var probe = await runspace.Session.ExecuteDebuggerCommandAsync("$psaPausedLocalMarker", cancellationToken: token)
                .WaitAsync(TimeSpan.FromSeconds(4), token);
            Assert.Equal("first", Assert.Single(probe.OutputObjects));
            Assert.False(gate.ReturnedNormally);
        }
        finally
        {
            gate.Release();
        }
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.True(runspace.IsDebuggerStopped);
        Assert.Equal(PausedCompletionGate.Draft, box.Text);
        Assert.Equal(PausedCompletionGate.Draft.Length, box.CaretIndex);
        Assert.False(popup.IsOpen);
        Assert.False(vm.IsCommandCompletionRefreshPending);
        Assert.DoesNotContain(runspace.TranscriptBlocks, row => row.CommandText == PausedCompletionGate.Draft);
    }

    [AvaloniaFact]
    public async Task PagingThePausedCandidateDetailsDoesNotChangeTheDraftSelectionOrStop()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        await StartWithBreakpointAsync(vm, runspace);
        var stop = runspace.CurrentDebuggerStop;
        var (commandBox, popup) = GetCommandControls(shell.Window);
        const string prefix = "[string]::Co";
        const string draft = prefix + " | Out-String";
        Assert.True(commandBox.Focus());
        commandBox.Text = draft;
        commandBox.CaretIndex = prefix.Length;
        Press(shell.Window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen && popup.Child!.Bounds.Height > 0);
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(popup.Child!);
        var scroller = details.FindControl<ScrollViewer>("DetailsScroller")!;
        await UiTestHost.WaitForAsync(() => scroller.Extent.Height - scroller.Viewport.Height > 1);
        var selected = runspace.SelectedCommandSuggestion;

        Press(shell.Window, Key.PageDown, PhysicalKey.PageDown, RawInputModifiers.Alt);
        Assert.InRange(scroller.Offset.Y, 1, scroller.Extent.Height - scroller.Viewport.Height);
        Assert.True(popup.IsOpen && commandBox.IsFocused);
        Assert.Same(selected, runspace.SelectedCommandSuggestion);
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.Equal(draft, commandBox.Text);
        Assert.Equal(prefix.Length, commandBox.CaretIndex);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.CommandText == draft);
        Press(shell.Window, Key.Escape, PhysicalKey.Escape);
        Assert.False(popup.IsOpen);
        Press(shell.Window, Key.PageDown, PhysicalKey.PageDown, RawInputModifiers.Alt);
        Assert.False(popup.IsOpen);
        Assert.Same(stop, runspace.CurrentDebuggerStop);
    }

    [AvaloniaFact]
    public async Task PageAndEdgeKeysPreviewExactPausedCandidatesWithoutEvaluatingTheDraft()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        await StartWithBreakpointAsync(vm, runspace);
        var (commandBox, popup) = GetCommandControls(shell.Window);
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        const string text = "[string]::";
        const string tail = " | Out-String; $global:psaPausedDraftRan = $true";
        var draft = text + tail;
        Assert.True(commandBox.Focus());
        commandBox.Text = draft;
        commandBox.CaretIndex = text.Length;
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen && runspace.CommandSuggestions.Count > 10);
        var list = UiTestHost.FindRequiredDescendant<ListBox>(popup.Child!, "SuggestionList");
        await UiTestHost.WaitForAsync(() => list.ContainerFromIndex(0)?.Bounds.Height > 0);
        var initial = runspace.SelectedCommandSuggestion;
        var stop = runspace.CurrentDebuggerStop;
        Press(window, Key.PageDown, PhysicalKey.PageDown);
        Assert.NotSame(initial, runspace.SelectedCommandSuggestion);
        Press(window, Key.End, PhysicalKey.End);
        var last = runspace.CommandSuggestions[^1];
        Assert.Same(last, runspace.SelectedCommandSuggestion);
        Assert.Equal(draft, commandBox.Text);
        Assert.Equal(text.Length, commandBox.CaretIndex);
        Assert.True(commandBox.IsFocused);
        Press(window, Key.Enter, PhysicalKey.Enter);
        var expected = draft[..last.ReplacementIndex] + last.CompletionText + draft[(last.ReplacementIndex + last.ReplacementLength)..];
        Assert.Equal(expected, commandBox.Text);
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.CommandText == draft || block.CommandText == expected);
    }

    [AvaloniaFact]
    public async Task ManualKeysCompleteStoppedMembersWithoutExecutionAndCallerSelectionIsDistinct()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        await StartWithBreakpointAsync(vm, runspace);
        var (commandBox, popup) = GetCommandControls(shell.Window);
        var active = runspace.SelectedCallStackFrame;
        Assert.Equal(0, active?.Index);
        var caller = Assert.Single(runspace.CallStackFrames, frame => frame.FrameInfo.FunctionName == "Invoke-PausedCompletionCaller");

        const string prefix = "$psaPausedValue.In";
        const string suffix = " | Out-String; $global:psaPausedDraftRan = $true";
        var draft = prefix + suffix;
        Assert.True(commandBox.Focus());
        shell.Window.KeyTextInput(draft);
        commandBox.CaretIndex = prefix.Length;
        Assert.Equal(draft, runspace.CommandText);

        Press(shell.Window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.Equal("InnerFirst", Assert.Single(runspace.CommandSuggestions).CompletionText);
        Assert.True(commandBox.IsFocused);

        runspace.SelectedCallStackFrame = caller;
        Assert.False(popup.IsOpen);
        Assert.Empty(runspace.CommandSuggestions);
        Press(shell.Window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.Equal("InnerCaller", Assert.Single(runspace.CommandSuggestions).CompletionText);
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal("$psaPausedValue.InnerCaller" + suffix, commandBox.Text);
        Assert.False(popup.IsOpen);

        runspace.SelectedCallStackFrame = active;
        Assert.True(commandBox.Focus());
        commandBox.Text = draft;
        commandBox.CaretIndex = prefix.Length;
        Press(shell.Window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        const string acceptedPrefix = "$psaPausedValue.InnerFirst";
        Assert.Equal(acceptedPrefix + suffix, commandBox.Text);
        Assert.Equal(acceptedPrefix.Length, commandBox.CaretIndex);
        Assert.False(popup.IsOpen);
        Assert.True(runspace.IsDebuggerStopped);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.CommandText == draft ||
            block.CommandText == acceptedPrefix + suffix);

        // Leave a popup open, then continue to the same line in a new invocation.
        commandBox.Text = draft;
        commandBox.CaretIndex = prefix.Length;
        Press(shell.Window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped &&
            !ReferenceEquals(runspace.SelectedCallStackFrame, active));
        Assert.False(popup.IsOpen);
        Assert.Empty(runspace.CommandSuggestions);

        Assert.True(commandBox.Focus());
        Press(shell.Window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.Equal("InnerSecond", Assert.Single(runspace.CommandSuggestions).CompletionText);
        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        Assert.Contains(false, runspace.ResultRows);

        commandBox.Text = string.Empty;
        shell.Window.KeyTextInput("[string]::IsNullOr");
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.Contains(runspace.CommandSuggestions, suggestion => suggestion.CompletionText == "IsNullOrEmpty(");
    }

    [AvaloniaFact]
    public async Task TypingDoesNotCallPausedCompleterAndSwitchingRunspacesDiscardsItsLateReply()
    {
        using var gate = new PausedCompletionGate();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var stopped = Assert.Single(vm.Runspaces);
        stopped.CommandText = gate.Script;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !stopped.IsBusy);

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var other = Assert.IsType<RunspaceTabViewModel>(vm.SelectedRunspace);
        vm.SelectedRunspace = stopped;
        await StartWithBreakpointAsync(vm, stopped);
        var (commandBox, popup) = GetCommandControls(shell.Window);
        Assert.True(commandBox.Focus());
        shell.Window.KeyTextInput(PausedCompletionGate.Draft);
        Assert.Equal(PausedCompletionGate.Draft, stopped.CommandText);
        await Task.Delay(350, TestContext.Current.CancellationToken);
        Assert.False(gate.IsEntered);
        Assert.False(popup.IsOpen);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        var request = vm.ForceRefreshCommandSuggestionsAsync(timeout.Token);
        try
        {
            await gate.WaitUntilEnteredAsync(timeout.Token);
            vm.SelectedRunspace = other;
            Assert.False(popup.IsOpen);

            vm.SelectedRunspace = stopped;
            Assert.True(commandBox.Focus());
            commandBox.CaretIndex = PausedCompletionGate.Draft.Length;
            Assert.Equal(PausedCompletionGate.Draft, stopped.CommandText);
        }
        finally
        {
            gate.Release();
        }

        await request.WaitAsync(timeout.Token);
        Assert.Empty(stopped.CommandSuggestions);
        Assert.Empty(other.CommandSuggestions);
        Assert.False(popup.IsOpen);
        Assert.True(stopped.IsDebuggerStopped);

        commandBox.Text = "$psaPausedLoc";
        commandBox.CaretIndex = commandBox.Text.Length;
        Press(shell.Window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.Contains(stopped.CommandSuggestions, suggestion => suggestion.CompletionText == "$psaPausedLocalMarker");
    }

    private static async Task StartWithBreakpointAsync(MainWindowViewModel vm, RunspaceTabViewModel runspace)
    {
        await vm.OpenDocumentFromPathAsync(PausedCompletionFixture.Path, TestContext.Current.CancellationToken);
        var document = vm.SelectedDocument!;
        document.CaretLine = PausedCompletionFixture.Line;
        await vm.ToggleBreakpointCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(PausedCompletionFixture.Line));
        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && runspace.SelectedCallStackFrame is not null);
    }

    private static (TextBox Box, Popup Popup) GetCommandControls(MainWindow window)
    {
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        return (workspace.FindControl<TextBox>("CommandBox")!, workspace.FindControl<Popup>("CommandSuggestionPopup")!);
    }

    private static void Press(Window window, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None) =>
        window.KeyPress(key, modifiers, physicalKey, null);
}
