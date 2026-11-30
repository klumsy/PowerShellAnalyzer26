using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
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
        var callerCaretRevealed = false;
        caller.PropertyChanged += (_, args) => callerCaretRevealed |= args.PropertyName == nameof(caller.CaretOffset);
        stack.SelectedItem = callerFrame;
        Assert.Same(caller, vm.SelectedDocument);
        Assert.True(callerCaretRevealed);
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

    private static Task ClickAsync(Window window, Control control) => Dispatcher.UIThread.InvokeAsync(() =>
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }).GetTask();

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

    private sealed class DelayedWorkspaceFiles(string pathToDelay) : IWorkspaceFileService
    {
        private readonly WorkspaceFileService _files = new();
        private readonly TaskCompletionSource _readStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<string> _delayedRead = new();
        private int _delayed;

        public Task WaitForReadAsync() => _readStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        public async Task ReleaseReadAsync(bool missing = false)
        {
            if (missing)
            {
                await Task.Run(() => _delayedRead.SetException(new FileNotFoundException(null, pathToDelay)));
            }
            else
            {
                var text = await _files.ReadAllTextAsync(pathToDelay, TestContext.Current.CancellationToken);
                await Task.Run(() => _delayedRead.SetResult(text));
            }

            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        }

        public Task<string> ReadAllTextAsync(string filePath, CancellationToken cancellationToken = default)
        {
            if (filePath == pathToDelay && Interlocked.Exchange(ref _delayed, 1) == 0)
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

        public Task CreateNewTextAsync(string filePath, string content, CancellationToken cancellationToken = default) =>
            _files.CreateNewTextAsync(filePath, content, cancellationToken);
    }
}
