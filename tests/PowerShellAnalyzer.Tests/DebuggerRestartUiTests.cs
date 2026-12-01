using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaloniaEdit;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerRestartUiTests
{
    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RestartRelaunchesAnUnchangedDraftWithoutSavingIt(bool untitled, bool stepAtEntry)
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-draft-restart-");
        var savedPath = Path.Combine(directory.FullName, "draft.ps1");
        var marker = Path.Combine(directory.FullName, "starts.txt");
        var quotedMarker = marker.Replace("'", "''", StringComparison.Ordinal);
        var diskText = $"[IO.File]::AppendAllText('{quotedMarker}', 'disk')";
        var draftText = $$"""
            [IO.File]::AppendAllLines('{{quotedMarker}}', [string[]]@($PSCommandPath))
            Start-Sleep -Seconds 60
            [IO.File]::AppendAllText('{{quotedMarker}}', 'tail')
            """;
        try
        {
            await File.WriteAllTextAsync(savedPath, diskText, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(directory.FullName);
            var (window, vm) = (shell.Window, shell.ViewModel);
            var runspace = Assert.Single(vm.Runspaces);
            if (!untitled)
            {
                await vm.OpenDocumentFromPathAsync(savedPath, token);
            }
            var entry = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
            Assert.Equal(untitled ? null : savedPath, entry.SourcePath);
            entry.Text = draftText;
            Assert.True(entry.IsDirty);
            runspace.CommandText = "'Unsubmitted console draft'";
            window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            PressKey(shell, stepAtEntry ? Key.F11 : Key.F5, stepAtEntry ? PhysicalKey.F11 : PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => stepAtEntry ? runspace.IsDebuggerStopped : runspace.IsDebuggerRunning && File.Exists(marker));
            var executedPath = untitled ? Assert.IsType<string>(entry.WorkingCopyPath) : savedPath;
            var delivery = runspace.ExecutionDeliveryId;
            var initialStopId = runspace.CurrentDebuggerStop?.StopId ?? 0;
            if (stepAtEntry)
            {
                Assert.Equal((executedPath, 1), (runspace.CurrentDebuggerStop!.ScriptPath, runspace.CurrentDebuggerStop.Line));
                Assert.False(File.Exists(marker));
            }

            await RestartByGestureAsync(shell, vm.RestartDebugCommand, RawInputModifiers.Control, token);
            await UiTestHost.WaitForAsync(() => runspace.ExecutionDeliveryId > delivery && (stepAtEntry
                ? runspace.CurrentDebuggerStop?.StopId > initialStopId
                : runspace.IsDebuggerRunning && new FileInfo(marker).Length >= 2 * (executedPath.Length + 1)));

            if (stepAtEntry)
            {
                Assert.Equal((executedPath, 1), (runspace.CurrentDebuggerStop!.ScriptPath, runspace.CurrentDebuggerStop.Line));
                Assert.False(File.Exists(marker));
                Assert.Equal(1, entry.CurrentExecutionLine);
                if (!untitled)
                {
                    Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-restarted-dirty-editor.png", shell.ContentRoot)));
                }
                PressKey(shell, Key.F5, PhysicalKey.F5);
                await UiTestHost.WaitForAsync(() => runspace.IsDebuggerRunning && File.Exists(marker));
            }

            await vm.StopCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
            Assert.Equal(Enumerable.Repeat(executedPath, stepAtEntry ? 1 : 2), await File.ReadAllLinesAsync(marker, token));
            Assert.Equal(diskText, await File.ReadAllTextAsync(savedPath, token));
            Assert.Same(entry, vm.SelectedDocument);
            Assert.True(entry.IsDirty);
            Assert.Equal(draftText, entry.Text);
            Assert.Equal("'Unsubmitted console draft'", runspace.CommandText);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DraftRestartWillNotRetireTheStopIfItsBufferOrWorkingCopyChanged(bool changeWorkingCopy)
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-draft-restart-change-");
        var marker = Path.Combine(directory.FullName, "should-not-run.txt");
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(directory.FullName);
            var vm = shell.ViewModel;
            var runspace = Assert.Single(vm.Runspaces);
            var entry = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
            entry.Text = $"[IO.File]::WriteAllText('{marker.Replace("'", "''", StringComparison.Ordinal)}', 'executed')";
            var original = entry.Text;
            PressKey(shell, Key.F11, PhysicalKey.F11);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && vm.RestartDebugCommand.CanExecute(null));
            var stop = Assert.IsType<DebugStopInfo>(runspace.CurrentDebuggerStop);
            var delivery = runspace.ExecutionDeliveryId;
            if (changeWorkingCopy)
            {
                var path = Assert.IsType<string>(entry.WorkingCopyPath);
                var changed = "# Different working copy";
                await File.WriteAllTextAsync(path, changed, token);
                await RestartByGestureAsync(shell, vm.RestartDebugCommand, RawInputModifiers.Control, token);
                Assert.Contains("private working copy changed", vm.StatusText, StringComparison.Ordinal);
                Assert.Equal(changed, await File.ReadAllTextAsync(path, token));
            }
            else
            {
                entry.Text += "\n# changed during debug";
                Assert.False(vm.RestartDebugCommand.CanExecute(null));
                entry.Text = original;
                Assert.False(vm.RestartDebugCommand.CanExecute(null));
            }

            Assert.True(runspace.IsDebuggerStopped);
            Assert.Same(stop, runspace.CurrentDebuggerStop);
            Assert.Equal(delivery, runspace.ExecutionDeliveryId);
            Assert.Equal(original, entry.Text);
            Assert.False(File.Exists(marker));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task RestartGestureStopsARunningSavedLaunchAndStartsThatEntryAgain()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-running-restart-");
        var path = Path.Combine(directory.FullName, "running.ps1");
        var marker = Path.Combine(directory.FullName, "starts.txt");
        try
        {
            await File.WriteAllTextAsync(path, $$"""
                [IO.File]::AppendAllText('{{marker.Replace("'", "''", StringComparison.Ordinal)}}', 'started;')
                Start-Sleep -Seconds 60
                [IO.File]::AppendAllText('{{marker.Replace("'", "''", StringComparison.Ordinal)}}', 'tail;')
                """, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(directory.FullName);
            var (window, vm) = (shell.Window, shell.ViewModel);
            window.Width = 1070;
            window.Height = 805;
            window.SetInspectorPaneWidth(245);
            var runspace = Assert.Single(vm.Runspaces);
            await vm.OpenDocumentFromPathAsync(path, token);
            var entry = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
            window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var debugger = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
            var restartButton = debugger.FindControl<Button>("RestartDebuggerButton")!;
            Assert.False(vm.RestartDebugCommand.CanExecute(null));

            PressKey(shell, Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerRunning && File.Exists(marker));
            var delivery = runspace.ExecutionDeliveryId;
            Assert.Equal("started;", await File.ReadAllTextAsync(marker, token));
            Assert.Null(runspace.CurrentDebuggerStop);
            Assert.True(vm.RestartDebugCommand.CanExecute(null));
            Assert.True(restartButton.IsEffectivelyVisible);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-restart-while-running.png", shell.ContentRoot)));

            await RestartByGestureAsync(shell, vm.RestartDebugCommand, RawInputModifiers.Control, token);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerRunning &&
                runspace.ExecutionDeliveryId > delivery && new FileInfo(marker).Length >= "started;started;".Length);
            Assert.Equal("started;started;", await File.ReadAllTextAsync(marker, token));
            Assert.Same(entry, vm.SelectedDocument);
            Assert.Same(runspace, vm.SelectedRunspace);
            Assert.Null(runspace.CurrentDebuggerStop);

            await vm.StopCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
            Assert.False(vm.RestartDebugCommand.CanExecute(null));
            Assert.Equal("started;started;", await File.ReadAllTextAsync(marker, token));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [AvaloniaTheory]
    [InlineData(RawInputModifiers.Control, false)]
    [InlineData(RawInputModifiers.Meta, true)]
    public async Task RestartGestureRelaunchesTheSavedEntryFromANestedStop(RawInputModifiers modifier, bool stepAtEntry)
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new RestartFixture();
        await fixture.WriteAsync(token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(fixture.Root);
        var (runspace, entry) = await PrepareAsync(shell, fixture, token);
        var menu = FindRestartMenu(shell);
        var restart = shell.ViewModel.RestartDebugCommand;
        Assert.False(restart.CanExecute(null));

        if (stepAtEntry)
        {
            PressKey(shell, Key.F11, PhysicalKey.F11);
            await WaitForEntryStopAsync(runspace, fixture);
            Assert.False(fixture.HasMarker);
        }
        PressKey(shell, Key.F5, PhysicalKey.F5);
        var first = await WaitForLeafStopAsync(shell, runspace, fixture);
        var leaf = shell.ViewModel.SelectedDocument;
        var delivery = runspace.ExecutionDeliveryId;
        Assert.NotSame(entry, leaf);
        Assert.Equal("entry;", await fixture.ReadMarkerAsync(token));
        Assert.True(restart.CanExecute(null));

        if (modifier == RawInputModifiers.Control)
        {
            await CaptureCompactRestartAsync(shell);
            await CaptureRestartMenuAsync(shell, menu);
        }

        await RestartByGestureAsync(shell, restart, modifier, token);
        var previousStopId = first.StopId;
        if (stepAtEntry)
        {
            var restartedEntry = await WaitForEntryStopAsync(runspace, fixture, previousStopId);
            Assert.Equal("entry;", await fixture.ReadMarkerAsync(token));
            Assert.Equal(fixture.Draft, runspace.CommandText);
            previousStopId = restartedEntry.StopId;
            PressKey(shell, Key.F5, PhysicalKey.F5);
        }
        var second = await WaitForLeafStopAsync(shell, runspace, fixture, previousStopId);
        Assert.Equal(Assert.Single(first.Breakpoints).Id, Assert.Single(second.Breakpoints).Id);
        Assert.True(runspace.ExecutionDeliveryId > delivery);
        Assert.Same(runspace, Assert.Single(shell.ViewModel.Runspaces));
        Assert.Same(runspace, shell.ViewModel.SelectedRunspace);
        Assert.Same(leaf, shell.ViewModel.SelectedDocument);
        Assert.Equal("entry;entry;", await fixture.ReadMarkerAsync(token));
        Assert.Equal(fixture.Draft, runspace.CommandText);

        PressKey(shell, Key.F5, PhysicalKey.F5);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.CurrentDebuggerStop is null);
        Assert.Equal("entry;entry;leaf;tail;", await fixture.ReadMarkerAsync(token));
        Assert.Equal(fixture.Draft, runspace.CommandText);
        Assert.False(restart.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task RestartRejectsExternalEntryChangesWithoutRetiringTheNativeStop()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new RestartFixture();
        await fixture.WriteAsync(token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(fixture.Root);
        var (runspace, entry) = await PrepareAsync(shell, fixture, token);
        var restart = shell.ViewModel.RestartDebugCommand;

        PressKey(shell, Key.F5, PhysicalKey.F5);
        var first = await WaitForLeafStopAsync(shell, runspace, fixture);
        var leaf = shell.ViewModel.SelectedDocument!;
        var frame = runspace.SelectedCallStackFrame;
        var delivery = runspace.ExecutionDeliveryId;
        var original = entry.Text;
        var changed = fixture.EntrySource("changed;");
        Assert.NotEqual(original, changed);
        await File.WriteAllTextAsync(fixture.Entry, changed, token);
        Assert.Equal(original, entry.Text);
        Assert.False(entry.IsDirty);

        await RestartByGestureAsync(shell, restart, RawInputModifiers.Control, token);

        Assert.Contains("saved entry script changed on disk", shell.ViewModel.StatusText, StringComparison.OrdinalIgnoreCase);
        Assert.Same(first, runspace.CurrentDebuggerStop);
        Assert.Equal(delivery, runspace.ExecutionDeliveryId);
        Assert.True(runspace.IsDebuggerStopped);
        Assert.True(runspace.IsBusy);
        Assert.False(runspace.IsWatchResumePending);
        Assert.Same(frame, runspace.SelectedCallStackFrame);
        Assert.Same(leaf, shell.ViewModel.SelectedDocument);
        Assert.Equal(first.Line, leaf.CurrentExecutionLine);
        Assert.Equal(original, entry.Text);
        Assert.Equal(changed, await File.ReadAllTextAsync(fixture.Entry, token));
        Assert.Equal("entry;", await fixture.ReadMarkerAsync(token));
        Assert.Equal(fixture.Draft, runspace.CommandText);

        var watch = await runspace.Session.TryEvaluatePausedWatchAsync(first.StopId, "$leafValue", first.ActiveFrameIndex,
            DebuggerWatchEvaluationMode.Automatic, token);
        Assert.NotNull(watch);
        Assert.Empty(watch.Errors);
        Assert.Equal(17, Assert.IsType<int>(Assert.Single(watch.OutputObjects)));
    }

    [AvaloniaFact]
    public async Task RestartRevalidatesTheEntryInTheEngineAfterThePreflightRead()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new RestartFixture();
        await fixture.WriteAsync(token);
        var changed = fixture.EntrySource("changed;");
        var files = new ChangeAfterReadFiles(fixture.Entry, changed);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(fixture.Root, configureServices:
            services => services.AddSingleton<IWorkspaceFileService>(files));
        var (runspace, entry) = await PrepareAsync(shell, fixture, token);
        PressKey(shell, Key.F5, PhysicalKey.F5);
        await WaitForLeafStopAsync(shell, runspace, fixture);
        var previousDelivery = runspace.ExecutionDeliveryId;

        files.Arm();
        await RestartByGestureAsync(shell, shell.ViewModel.RestartDebugCommand, RawInputModifiers.Control, token);
        await UiTestHost.WaitForAsync(() => runspace.ExecutionDeliveryId > previousDelivery && !runspace.IsBusy);
        Assert.Equal(1, files.Changes);
        Assert.Contains("Debug not started", runspace.StatusText, StringComparison.Ordinal);
        Assert.Contains("changed on disk", runspace.StatusText, StringComparison.Ordinal);
        Assert.Null(runspace.CurrentDebuggerStop);
        Assert.False(runspace.IsDebuggerStopped);
        Assert.Equal("entry;", await fixture.ReadMarkerAsync(token));
        Assert.NotEqual(changed, entry.Text);
        Assert.Equal(changed, await File.ReadAllTextAsync(fixture.Entry, token));
        Assert.Equal(fixture.Draft, runspace.CommandText);
    }

    private static async Task<(RunspaceTabViewModel Runspace, DocumentTabViewModel Entry)> PrepareAsync(
        UiShellHandle shell, RestartFixture fixture, CancellationToken token)
    {
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        await shell.ViewModel.OpenDocumentFromPathAsync(fixture.Entry, token);
        var entry = Assert.IsType<DocumentTabViewModel>(shell.ViewModel.SelectedDocument);
        Assert.Equal(fixture.Entry, entry.SourcePath);
        Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(fixture.Leaf, 2, cancellationToken: token));
        runspace.CommandText = fixture.Draft;
        return (runspace, entry);
    }

    private static async Task<DebugStopInfo> WaitForLeafStopAsync(
        UiShellHandle shell, RunspaceTabViewModel runspace, RestartFixture fixture, long previousStop = 0)
    {
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && runspace.CurrentDebuggerStop is { } stop &&
            stop.StopId > previousStop && stop.ScriptPath == fixture.Leaf &&
            shell.ViewModel.SelectedDocument is { CurrentExecutionLine: 2 } selected && selected.SourcePath == fixture.Leaf);
        var current = Assert.IsType<DebugStopInfo>(runspace.CurrentDebuggerStop);
        Assert.False(current.IsAttachedRunspace);
        Assert.Equal((2, 1), (current.Line, current.Column));
        Assert.False(current.CallStack[current.ActiveFrameIndex].IsHostInfrastructure);
        var caller = Assert.Single(current.CallStack, frame => frame.ScriptPath == fixture.Entry && !frame.IsHostInfrastructure);
        Assert.Equal(2, caller.Line);
        return current;
    }

    private static async Task<DebugStopInfo> WaitForEntryStopAsync(
        RunspaceTabViewModel runspace, RestartFixture fixture, long previousStop = 0)
    {
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && runspace.CurrentDebuggerStop is { } stop &&
            stop.StopId > previousStop && stop.ScriptPath == fixture.Entry);
        var current = Assert.IsType<DebugStopInfo>(runspace.CurrentDebuggerStop);
        Assert.False(current.IsAttachedRunspace);
        Assert.Equal((1, 1), (current.Line, current.Column));
        Assert.Empty(current.Breakpoints);
        return current;
    }

    private static MenuItem FindRestartMenu(UiShellHandle shell)
    {
        var item = Assert.IsType<MenuItem>(shell.Window.FindControl<MenuItem>("RestartDebuggerMenuItem"));
        Assert.Same(shell.ViewModel.RestartDebugCommand, item.Command);
        return item;
    }

    private static async Task RestartByGestureAsync(UiShellHandle shell, IAsyncRelayCommand restart, RawInputModifiers modifier,
        CancellationToken token)
    {
        Assert.True(restart.CanExecute(null));
        var previous = restart.ExecutionTask;
        PressKey(shell, Key.F5, PhysicalKey.F5, modifier | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => restart.ExecutionTask is { } task && !ReferenceEquals(task, previous));
        await restart.ExecutionTask!.WaitAsync(TimeSpan.FromSeconds(12), token);
    }

    private static void PressKey(UiShellHandle shell, Key key, PhysicalKey physicalKey,
        RawInputModifiers modifiers = RawInputModifiers.None)
    {
        Assert.True(UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor").TextArea.Focus());
        shell.Window.KeyPress(key, modifiers, physicalKey, null);
        shell.Window.KeyRelease(key, modifiers, physicalKey, null);
    }

    private static async Task CaptureRestartMenuAsync(UiShellHandle shell, MenuItem menu)
    {
        var debug = Assert.IsType<MenuItem>(menu.Parent);
        var center = debug.TranslatePoint(new Point(debug.Bounds.Width / 2, debug.Bounds.Height / 2), shell.Window)!.Value;
        shell.Window.MouseDown(center, MouseButton.Left);
        shell.Window.MouseUp(center, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => debug.IsSubMenuOpen && menu.IsEffectivelyVisible &&
            menu.IsEffectivelyEnabled && menu.Bounds.Width > 0);
        var popup = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(menu));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(popup, "debugger-restart-menu.png", shell.ContentRoot)));
        debug.IsSubMenuOpen = false;
    }

    private static async Task CaptureCompactRestartAsync(UiShellHandle shell)
    {
        var window = shell.Window;
        window.Width = 900;
        window.Height = 700;
        window.SetInspectorPaneWidth(220);
        var toggle = Assert.IsType<ToggleButton>(window.FindControl<ToggleButton>("InspectorDebuggerModeButton"));
        var view = Assert.IsType<DebuggerToolView>(window.FindControl<DebuggerToolView>("InspectorDebuggerView"));
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var bar = Assert.IsType<WrapPanel>(view.FindControl<WrapPanel>("DebugActionBar"));
        var restart = Assert.IsType<Button>(view.FindControl<Button>("RestartDebuggerButton"));
        var pane = Assert.IsType<Border>(window.FindControl<Border>("InspectorPane"));
        await UiTestHost.WaitForAsync(() => Math.Abs(pane.Bounds.Width - 220) <= 1 &&
            restart is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Bounds.Width: > 0 });
        Assert.Same(shell.ViewModel.RestartDebugCommand, restart.Command);
        Assert.Equal("Restart Debugging", AutomationProperties.GetName(restart));
        Assert.InRange(restart.Bounds.Width, 28, 30);
        Assert.InRange(restart.Bounds.Right, 0, bar.Bounds.Width + 0.5);
        Assert.InRange(restart.Bounds.Bottom, 0, bar.Bounds.Height + 0.5);
        Assert.DoesNotContain(bar.Children.OfType<Button>(), button => !ReferenceEquals(button, restart) &&
            button.IsEffectivelyVisible && button.Bounds.Intersects(restart.Bounds));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-restart-compact-220.png", shell.ContentRoot)));
    }

    private sealed class RestartFixture : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-restart-ui-");

        public string Root => _directory.FullName;
        public string Entry => Path.Combine(Root, "entry.ps1");
        public string Leaf => Path.Combine(Root, "leaf.ps1");
        private string Marker => Path.Combine(Root, "marker.txt");
        public bool HasMarker => File.Exists(Marker);
        public string Draft => AppendMarker("draft;");

        public async Task WriteAsync(CancellationToken token)
        {
            await File.WriteAllTextAsync(Entry, EntrySource("entry;"), token);
            await File.WriteAllTextAsync(Leaf, $"$leafValue = 17\n{AppendMarker("leaf;")}\n", token);
        }

        public string EntrySource(string marker) =>
            $"{AppendMarker(marker)}\n& \"$PSScriptRoot/leaf.ps1\"\n{AppendMarker("tail;")}\n";

        public Task<string> ReadMarkerAsync(CancellationToken token) => File.ReadAllTextAsync(Marker, token);

        private string AppendMarker(string value) => $"[IO.File]::AppendAllText('{Marker.Replace("'", "''")}', '{value}')";

        public void Dispose() => _directory.Delete(recursive: true);
    }

    private sealed class ChangeAfterReadFiles(string path, string changed) : IWorkspaceFileService
    {
        private readonly WorkspaceFileService _files = new();
        private int _armed;
        private int _changes;

        public int Changes => Volatile.Read(ref _changes);
        public void Arm() => Volatile.Write(ref _armed, 1);

        public async Task<string> ReadAllTextAsync(string filePath, CancellationToken cancellationToken = default)
        {
            var captured = await _files.ReadAllTextAsync(filePath, cancellationToken);
            if (filePath == path && Interlocked.Exchange(ref _armed, 0) == 1)
            {
                await _files.WriteAllTextAsync(path, changed, cancellationToken);
                Interlocked.Increment(ref _changes);
            }
            return captured;
        }

        public Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string directoryPath, CancellationToken cancellationToken = default) =>
            _files.GetEntriesAsync(directoryPath, cancellationToken);

        public Task WriteAllTextAsync(string filePath, string content, CancellationToken cancellationToken = default) =>
            _files.WriteAllTextAsync(filePath, content, cancellationToken);

        public Task<WorkspaceFileWriteResult> WriteExistingTextIfUnchangedAsync(string filePath, string expectedText,
            string content, CancellationToken cancellationToken = default) =>
            _files.WriteExistingTextIfUnchangedAsync(filePath, expectedText, content, cancellationToken);

        public Task CreateNewTextAsync(string filePath, string content, CancellationToken cancellationToken = default) =>
            _files.CreateNewTextAsync(filePath, content, cancellationToken);
    }
}
