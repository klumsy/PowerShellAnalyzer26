using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerEntryUiTests
{
    [AvaloniaFact]
    public async Task PendingConsoleInputBlocksF5OnlyInItsRunspaceAndTheNextF5HitsTheNativeBreakpoint()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        const string source = "$reading = 23\nWrite-Output 'debug launch completed'\n";
        await File.WriteAllTextAsync(files.CallerPath, source, token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var first = Assert.Single(vm.Runspaces);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var peer = vm.SelectedRunspace!;
        Assert.NotSame(first, peer);
        vm.SelectedRunspace = first;
        await vm.OpenDocumentFromPathAsync(files.CallerPath, token);
        var document = vm.SelectedDocument!;
        Assert.NotNull(await first.Session.ToggleLineBreakpointAsync(files.CallerPath, 2, cancellationToken: token));
        var toolbarDebug = window.FindControl<Button>("DebugToolbarButton")!;
        var toolbarLabel = window.FindControl<TextBlock>("DebugToolbarLabel")!;
        var commandDebug = UiTestHost.FindRequiredDescendant<Button>(window, "CommandDebugButton");
        var debugMenu = window.FindControl<MenuItem>("DebugMenu")!;
        var debugMenuItem = debugMenu.Items.OfType<MenuItem>()
            .Single(item => ReferenceEquals(item.Command, vm.StartOrContinueDebugCommand));
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);

        const string waiting = "$answer = Read-Host 'Hold this runspace'; \"Received: $answer\"";
        first.CommandText = waiting;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => first.IsBusy && first.PendingHostPrompt is not null);
        Assert.False(toolbarDebug.IsEffectivelyEnabled);
        Assert.False(commandDebug.IsEffectivelyEnabled);
        Assert.Equal(("Debug", "Debug"), (toolbarLabel.Text, commandDebug.Content as string));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        var debugWidth = commandDebug.Bounds.Width;
        await CheckDebugMenuAsync(false);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debug-readiness-pending-input.png", shell.ContentRoot)));
        Assert.False(vm.DebugDocumentCommand.CanExecute(null));
        Assert.False(vm.StepIntoCommand.CanExecute(null));
        var prompt = first.PendingHostPrompt;
        Assert.True(editor.FocusEditor());
        F5();
        await vm.DebugDocumentCommand.ExecuteAsync(null); // A direct command invocation must also honor readiness.
        Assert.Same(prompt, first.PendingHostPrompt);
        Assert.Equal(waiting, first.LastExecutionScriptText);
        Assert.Null(first.CurrentDebuggerStop);
        Assert.Single(first.TranscriptBlocks, block => block.HasCommandText);

        vm.SelectedRunspace = peer;
        await UiTestHost.WaitForAsync(() => DebugControlsAre(true));
        await CheckDebugMenuAsync(true);
        Assert.True(vm.DebugDocumentCommand.CanExecute(null));
        Assert.Same(prompt, first.PendingHostPrompt);
        vm.SelectedRunspace = first;
        var input = UiTestHost.FindRequiredDescendant<HostPromptCard>(window).FindControl<TextBox>("HostPromptInput")!;
        await UiTestHost.WaitForAsync(() => input.IsEffectivelyVisible && DebugControlsAre(false));
        Assert.True(input.Focus());
        window.KeyTextInput("ready");
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => !first.IsBusy && DebugControlsAre(true) &&
            first.ConsoleTranscript.Contains("Received: ready", StringComparison.Ordinal));

        Assert.True(editor.FocusEditor());
        F5();
        await UiTestHost.WaitForAsync(() => first.CurrentDebuggerStop?.Line == 2 && document.CurrentExecutionLine == 2 && DebugControlsAre(true));
        Assert.False(vm.DebugDocumentCommand.CanExecute(null));
        Assert.True(vm.ContinueDebugCommand.CanExecute(null));
        Assert.Equal(("Continue", "Continue"), (toolbarLabel.Text, commandDebug.Content as string));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        // Continue is wider by design. Idle actions should give that space back to input.
        Assert.True(commandDebug.Bounds.Width > debugWidth);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debug-readiness-native-breakpoint.png", shell.ContentRoot)));
        F5();
        await UiTestHost.WaitForAsync(() => !first.IsBusy && first.ResultRows.Contains("debug launch completed"));
        Assert.Null(first.CurrentDebuggerStop);
        Assert.True(DebugControlsAre(true));
        Assert.Equal(("Debug", "Debug"), (toolbarLabel.Text, commandDebug.Content as string));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        Assert.InRange(commandDebug.Bounds.Width - debugWidth, -0.5, 0.5);
        Assert.DoesNotContain(peer.TranscriptBlocks, block => block.HasCommandText);

        void F5()
        {
            window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
            window.KeyRelease(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        }

        bool DebugControlsAre(bool enabled) => toolbarDebug.IsEffectivelyEnabled == enabled &&
            commandDebug.IsEffectivelyEnabled == enabled;

        async Task CheckDebugMenuAsync(bool enabled)
        {
            var point = debugMenu.TranslatePoint(new Point(debugMenu.Bounds.Width / 2, debugMenu.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            await UiTestHost.WaitForAsync(() => debugMenu.IsSubMenuOpen && debugMenuItem.IsEffectivelyVisible);
            Assert.Equal(enabled, debugMenuItem.IsEffectivelyEnabled);
            debugMenu.IsSubMenuOpen = false;
        }
    }

    [AvaloniaTheory]
    [InlineData("saved")]
    [InlineData("dirty")]
    [InlineData("untitled")]
    public async Task IdleF11StopsAtFirstUserLineAndPausedF11StillSteps(string sourceKind)
    {
        var directory = Directory.CreateTempSubdirectory("psa-entry-ui-");
        var artifactRoot = Path.Combine(directory.FullName, "artifacts");
        var savedPath = Path.Combine(directory.FullName, "entry.ps1");
        var token = TestContext.Current.CancellationToken;
        const string source = "# header\n\n$entryValue = 'ran-user-source'\nWrite-Output $entryValue";
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(artifactRoot);
            var viewModel = shell.ViewModel;
            var runspace = Assert.Single(viewModel.Runspaces);
            if (sourceKind != "untitled")
            {
                await File.WriteAllTextAsync(savedPath, sourceKind == "saved" ? source : "'old saved text'", token);
                await viewModel.OpenDocumentFromPathAsync(savedPath, token);
            }

            var document = viewModel.SelectedDocument!;
            if (sourceKind != "saved")
            {
                document.Text = source;
            }

            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
            editor.TextArea.Focus();
            Assert.True(viewModel.StepIntoCommand.CanExecute(null));

            shell.Window.KeyPress(Key.F11, RawInputModifiers.None, PhysicalKey.F11, null);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 3, timeoutMs: 12000);
            var firstStopId = runspace.CurrentDebuggerStop!.StopId;
            Assert.True(firstStopId > 0);

            var sourcePath = sourceKind == "untitled" ? Assert.IsType<string>(document.WorkingCopyPath) : savedPath;
            Assert.Same(document, viewModel.SelectedDocument);
            Assert.Equal(sourcePath, runspace.SelectedCallStackFrame?.FrameInfo.ScriptPath);
            Assert.Empty(document.BreakpointLines);
            Assert.Empty(runspace.Breakpoints);
            Assert.DoesNotContain(runspace.DebuggerLocals, local => local.Name == "entryValue" && local.DisplayValue == "ran-user-source");

            shell.Window.KeyPress(Key.F11, RawInputModifiers.None, PhysicalKey.F11, null);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 4, timeoutMs: 12000);
            Assert.True(runspace.CurrentDebuggerStop!.StopId > firstStopId);

            shell.Window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Contains("ran-user-source"));
            Assert.False(runspace.IsDebuggerStopped);
            Assert.Null(document.CurrentExecutionLine);
            Assert.Empty(runspace.Breakpoints);

            if (sourceKind == "dirty")
            {
                Assert.True(document.IsDirty);
                Assert.Equal("'old saved text'", await File.ReadAllTextAsync(savedPath, token));
            }
            else if (sourceKind == "untitled")
            {
                Assert.Null(document.SourcePath);
                Assert.StartsWith("DebugSessions" + Path.DirectorySeparatorChar, Path.GetRelativePath(artifactRoot, sourcePath));
                Assert.Equal(source, await File.ReadAllTextAsync(sourcePath, token));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task IdleF5RunsPastEntryAndF11IsDisabledDuringAnUnpausedRun()
    {
        var directory = Directory.CreateTempSubdirectory("psa-step-entry-f5-ui-");
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(directory.FullName);
            var runspace = Assert.Single(shell.ViewModel.Runspaces);
            var document = Assert.Single(shell.ViewModel.Documents);
            document.Text = "[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'ran'), 'F5 ran'); Start-Sleep -Seconds 30";

            shell.Window.Focus();
            shell.Window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
            await UiTestHost.WaitForAsync(() => runspace.IsBusy && document.WorkingCopyPath is { } path &&
                File.Exists(Path.Combine(Path.GetDirectoryName(path)!, "ran")));
            Assert.False(runspace.IsDebuggerStopped);
            Assert.Null(document.CurrentExecutionLine);
            Assert.False(shell.ViewModel.StepIntoCommand.CanExecute(null));

            shell.Window.KeyPress(Key.F11, RawInputModifiers.None, PhysicalKey.F11, null);
            shell.Window.KeyPress(Key.F5, RawInputModifiers.Shift, PhysicalKey.F5, null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
            Assert.False(runspace.IsDebuggerStopped);
            Assert.True(shell.ViewModel.StepIntoCommand.CanExecute(null));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
