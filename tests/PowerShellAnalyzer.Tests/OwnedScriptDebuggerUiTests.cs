using System.Threading.Channels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class OwnedScriptDebuggerUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MenuStartsPrivateDebuggerStepsAndDetachesWithoutStoppingItsOutput(bool detachWhileRunning)
    {
        using var files = new ScriptFile("""
            $station = 'North Array'
            Write-Output "Calibrated $station"
            while (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'release.txt'))) {
                Start-Sleep -Milliseconds 20
            }
            Write-Output 'Detached tail'
            """);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, TestContext.Current.CancellationToken);
        Open(shell.Window, "StartOwnedScriptDebuggerMenuItem");
        var window = Assert.Single(shell.Window.OwnedWindows.OfType<OwnedScriptDebuggerWindow>());
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var debugger = Assert.IsType<OwnedScriptDebuggerViewModel>(window.DataContext);
        var status = window.FindControl<TextBlock>("OwnedDebugState")!;
        var source = window.FindControl<TextBox>("OwnedDebugSource")!;
        var output = window.FindControl<TextBox>("OwnedDebugOutput")!;
        var stack = window.FindControl<DataGrid>("OwnedDebugFrames")!;
        var locals = window.FindControl<DataGrid>("OwnedDebugLocals")!;
        Assert.Equal(files.Path, debugger.SourcePath);
        Assert.Equal("Ready to start", status.Text);
        Assert.False(Button(window, "OwnedDebugDetach").IsEnabled);

        Click(window, Button(window, "OwnedDebugLaunch"));
        await UiTestHost.WaitForAsync(() => status.Text == "Paused" && debugger.StopId is > 0);
        var entry = debugger.StopId;
        Assert.Contains(">    1", source.Text);
        Assert.StartsWith($"{Path.GetFileName(files.Path)}:1:", debugger.Location);

        Click(window, Button(window, "OwnedDebugStepOver"));
        await UiTestHost.WaitForAsync(() => debugger.StopId is > 0 && debugger.StopId != entry &&
            debugger.Locals.Any(local => local.Name == "station" && local.Value.Contains("North Array", StringComparison.Ordinal)));
        var paused = debugger.StopId;
        Assert.Contains(">    2", source.Text);
        await UiTestHost.WaitForAsync(() => stack.GetVisualDescendants().OfType<DataGridRow>().Any(row => row.Bounds.Height > 0) &&
            locals.GetVisualDescendants().OfType<DataGridRow>().Any(row => row.Bounds.Height > 0));
        if (!detachWhileRunning)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-owned-script-paused-minimum.png", shell.ContentRoot)));
        }

        window.Close();
        await UiTestHost.WaitForAsync(() => !window.IsVisible);
        Assert.Equal(paused, debugger.StopId);
        Assert.True(shell.Window.IsVisible);
        runspace.CommandText = "Write-Output 'Workbench is independent'";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.ConsoleTranscript.Contains("Workbench is independent", StringComparison.Ordinal));
        Assert.Equal(paused, debugger.StopId);

        Open(shell.Window, "ShowOwnedScriptDebuggerMenuItem");
        await UiTestHost.WaitForAsync(() => window.IsVisible);
        Assert.Same(window, Assert.Single(shell.Window.OwnedWindows.OfType<OwnedScriptDebuggerWindow>()));
        Open(shell.Window, "StartOwnedScriptDebuggerMenuItem");
        Assert.Same(debugger, shell.ViewModel.OwnedScriptDebugger);
        if (detachWhileRunning)
        {
            Click(window, Button(window, "OwnedDebugContinue"));
            await UiTestHost.WaitForAsync(() => status.Text == "Running" && debugger.StopId is null &&
                output.Text?.Contains("Calibrated North Array", StringComparison.Ordinal) == true);
            Assert.True(Button(window, "OwnedDebugDetach").IsEnabled);
        }
        Click(window, Button(window, "OwnedDebugDetach"));
        await UiTestHost.WaitForAsync(() => status.Text == "Detached");
        Assert.False(Button(window, "OwnedDebugContinue").IsEnabled);
        Assert.False(Button(window, "OwnedDebugDetach").IsEnabled);
        await File.WriteAllTextAsync(files.ReleasePath, string.Empty, TestContext.Current.CancellationToken);
        await UiTestHost.WaitForAsync(() => status.Text == "Completed" && output.Text?.Contains("Detached tail") == true);
        Assert.Contains("Calibrated North Array", output.Text);
        Assert.DoesNotContain("Detached tail", runspace.ConsoleTranscript);
        Assert.Same(runspace, Assert.Single(shell.ViewModel.Runspaces));
    }

    [AvaloniaFact]
    public async Task StartRejectsUnsavedOrChangedSourceWithoutRunningIt()
    {
        const string original = "throw 'Unexpected original invocation'";
        using var files = new ScriptFile(original);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        Open(shell.Window, "StartOwnedScriptDebuggerMenuItem");
        Assert.Empty(shell.Window.OwnedWindows);
        Assert.Contains("clean, saved local", shell.ViewModel.StatusText);

        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, TestContext.Current.CancellationToken);
        Open(shell.Window, "StartOwnedScriptDebuggerMenuItem");
        var first = Assert.Single(shell.Window.OwnedWindows.OfType<OwnedScriptDebuggerWindow>());
        var document = shell.ViewModel.SelectedDocument!;
        document.Text += "\n# Changed buffer";
        Click(first, Button(first, "OwnedDebugLaunch"));
        var rejected = Assert.IsType<OwnedScriptDebuggerViewModel>(first.DataContext);
        Assert.Equal("Script changed", rejected.Status);
        Assert.Empty(rejected.Output);
        Assert.True(document.IsDirty);

        document.LoadPersistedText(original, files.Path);
        Open(shell.Window, "StartOwnedScriptDebuggerMenuItem");
        var next = Assert.Single(shell.Window.OwnedWindows.OfType<OwnedScriptDebuggerWindow>());
        Assert.NotSame(first, next);
        await File.WriteAllTextAsync(files.Path, "throw 'Unexpected replaced invocation'", TestContext.Current.CancellationToken);
        Click(next, Button(next, "OwnedDebugLaunch"));
        var debugger = Assert.IsType<OwnedScriptDebuggerViewModel>(next.DataContext);
        await UiTestHost.WaitForAsync(() => debugger.Status == "Could not verify source");
        Assert.Null(debugger.StopId);
        Assert.DoesNotContain("Unexpected replaced invocation", debugger.Output);
        Assert.Equal(original, document.Text);
    }

    [AvaloniaFact]
    public async Task LateActionsRespectTheNextStopAndOwnerDisposalCancelsTheHandle()
    {
        using var files = new ScriptFile("# fixture");
        var fake = new ControlledLauncher();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOwnedScriptDebugLauncher>(fake));
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, TestContext.Current.CancellationToken);
        var debugger = shell.ViewModel.PrepareOwnedScriptDebugger()!;
        debugger.Launch();
        await fake.Launched.Task.WaitAsync(TestContext.Current.CancellationToken);
        Assert.False(debugger.CanDetach);
        fake.SendStop(11, files.Path);
        await UiTestHost.WaitForAsync(() => debugger.StopId == 11);

        var step = debugger.ResumeAsync(DebugResumeActionKind.StepOver);
        Assert.Equal(11, await fake.ResumeId.Task.WaitAsync(TestContext.Current.CancellationToken));
        fake.SendResume(DebugResumeActionKind.StepOver);
        fake.SendStop(12, files.Path);
        await UiTestHost.WaitForAsync(() => debugger.StopId == 12);
        fake.ResumeOutcome.SetResult(true);
        await step;
        Assert.Equal(12, debugger.StopId);

        var detach = debugger.DetachAsync();
        Assert.Equal(12, await fake.DetachId.Task.WaitAsync(TestContext.Current.CancellationToken));
        fake.SendStop(13, files.Path);
        await UiTestHost.WaitForAsync(() => debugger.StopId == 13);
        fake.DetachOutcome.SetResult(false);
        await detach;
        Assert.Equal(13, debugger.StopId);
        Assert.True(debugger.CanResume);
        Assert.Equal(1, fake.DetachCalls);
        Assert.Contains("Nothing was applied", debugger.Notice);

        await shell.ViewModel.DisposeAsync();
        Assert.True(fake.OwnerToken.IsCancellationRequested);
        Assert.True(fake.IsDisposed);
        Assert.False(debugger.CanResume || debugger.CanDetach);
        Assert.Null(debugger.StopId);
        await debugger.DetachAsync();
        Assert.Equal(1, fake.DetachCalls);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WorkbenchCloseWaitsForThePrivateHandleAfterReviewOrContextReplacement(bool reviewDirty)
    {
        const string text = "# clean script";
        using var files = new ScriptFile(text);
        var fake = new ControlledLauncher { HoldDisposal = true };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOwnedScriptDebugLauncher>(fake));
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, TestContext.Current.CancellationToken);
        var debugger = shell.ViewModel.PrepareOwnedScriptDebugger()!;
        debugger.Launch();
        await fake.Launched.Task.WaitAsync(TestContext.Current.CancellationToken);
        fake.SendStop(11, files.Path);
        await UiTestHost.WaitForAsync(() => debugger.CanResume);

        try
        {
            if (reviewDirty)
            {
                var document = shell.ViewModel.SelectedDocument!;
                document.Text += "\n# Unsaved";
                shell.Window.Close();
                await UiTestHost.WaitForAsync(() => shell.Window.OwnedWindows.OfType<DocumentConfirmationWindow>().Any());
                var confirm = Assert.Single(shell.Window.OwnedWindows.OfType<DocumentConfirmationWindow>());
                await UiTestHost.WaitForAsync(() => Button(confirm, "CancelChangesButton").Bounds.Width > 0);
                Click(confirm, Button(confirm, "CancelChangesButton"));
                await UiTestHost.WaitForAsync(() => !confirm.IsVisible);
                Assert.True(shell.Window.IsVisible);
                Assert.False(fake.OwnerToken.IsCancellationRequested);
                Assert.True(debugger.CanResume);
                document.LoadPersistedText(text, files.Path);
            }
            else
            {
                shell.Window.DataContext = null;
            }

            shell.Window.Close();
            await fake.DisposeStarted.Task.WaitAsync(TestContext.Current.CancellationToken);
            Assert.True(shell.Window.IsVisible);
            Assert.False(debugger.CanResume || debugger.CanDetach);
        }
        finally
        {
            fake.FinishDisposal.TrySetResult();
        }

        await UiTestHost.WaitForAsync(() => !shell.Window.IsVisible);
        Assert.True(fake.IsDisposed);
    }

    private static void Open(MainWindow window, string name) =>
        window.FindControl<MenuItem>(name)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static Button Button(Window window, string name) => window.FindControl<Button>(name)!;

    private static void Click(Window window, Button button)
    {
        var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private sealed class ScriptFile : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("psa-owned-debug");
        public string Path { get; }
        public string ReleasePath => System.IO.Path.Combine(_root.FullName, "release.txt");

        public ScriptFile(string text)
        {
            Path = System.IO.Path.Combine(_root.FullName, "Station calibration.ps1");
            File.WriteAllText(Path, text);
        }

        public void Dispose() => _root.Delete(recursive: true);
    }

    private sealed class ControlledLauncher : IOwnedScriptDebugLauncher, IOwnedScriptDebugInvocation
    {
        private readonly Channel<SessionEvent> _events = Channel.CreateUnbounded<SessionEvent>();
        public TaskCompletionSource Launched { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<long?> DetachId { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> DetachOutcome { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<long> ResumeId { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ResumeOutcome { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource DisposeStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FinishDisposal { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ChannelReader<SessionEvent> Events => _events.Reader;
        public int DetachCalls { get; private set; }
        public bool IsDisposed { get; private set; }
        public CancellationToken OwnerToken { get; private set; }
        public bool HoldDisposal { get; init; }

        public Task<IOwnedScriptDebugInvocation> LaunchAsync(string path, string source, CancellationToken ownerCancellation)
        {
            OwnerToken = ownerCancellation;
            Launched.SetResult();
            return Task.FromResult<IOwnedScriptDebugInvocation>(this);
        }

        public Task<bool> TryResumeAsync(long stopId, DebugResumeActionKind action)
        {
            ResumeId.TrySetResult(stopId);
            return ResumeOutcome.Task;
        }

        public Task<bool> TryDetachAsync(long? stopId)
        {
            DetachCalls++;
            DetachId.TrySetResult(stopId);
            return DetachOutcome.Task;
        }

        public void SendStop(long id, string path) => _events.Writer.TryWrite(new DebuggerStoppedEvent(
            new DebugStopInfo(path, 1, 1, "Script", "Script", 0, [], [], []) { StopId = id }, DateTimeOffset.UtcNow));

        public void SendResume(DebugResumeActionKind action) =>
            _events.Writer.TryWrite(new DebuggerResumedEvent(action, DateTimeOffset.UtcNow));

        public async ValueTask DisposeAsync()
        {
            DisposeStarted.TrySetResult();
            if (HoldDisposal)
            {
                await FinishDisposal.Task.ConfigureAwait(false);
            }
            IsDisposed = true;
            _events.Writer.TryComplete();
        }
    }
}
