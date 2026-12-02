using System.Collections.Concurrent;
using System.Reflection;
using System.Threading.Channels;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerRestartRaceUiTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);
    private const string Source = "Write-Output 'original'\n";

    [AvaloniaTheory]
    [InlineData("local breakpoint")]
    [InlineData("attached breakpoint")]
    [InlineData("natural completion")]
    [InlineData("runspace round trip")]
    [InlineData("source edited")]
    [InlineData("engine rejects")]
    public async Task RunningRestartUsesOnlyTheOriginalLaunchAcrossPreflightRaces(string change)
    {
        using var fixture = new SavedScript();
        var files = new GatedWorkspaceFiles(fixture.Path);
        await using var shell = await LaunchAsync(fixture, files);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        RunspaceTabViewModel? peer = null;
        if (change == "runspace round trip")
        {
            await vm.NewRunspaceCommand.ExecuteAsync(null);
            peer = Assert.Single(vm.Runspaces, candidate => !ReferenceEquals(candidate, runspace));
            vm.SelectedRunspace = runspace;
        }
        var token = TestContext.Current.CancellationToken;
        await vm.OpenDocumentFromPathAsync(fixture.Path, token);
        var document = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
        var session = (ControlledSession)runspace.Session;
        await vm.DebugDocumentCommand.ExecuteAsync(null);
        var original = Assert.Single(session.Launches);
        var launchId = Assert.IsType<Guid>(original.Request.DebugLaunchId);
        AssertSavedLaunch(original.Request, fixture.Path);
        Assert.True(runspace.IsDebuggerRunning);
        Assert.Null(runspace.CurrentDebuggerStop);
        Assert.True(vm.RestartDebugCommand.CanExecute(null));

        files.Arm();
        var pending = vm.RestartDebugCommand.ExecuteAsync(null);
        try
        {
            Assert.False(await files.Entered.Task.WaitAsync(Timeout, token));
            Assert.Empty(session.LaunchStopRequests);
            DebugStopInfo? lateStop = null;
            if (change is "local breakpoint" or "attached breakpoint")
            {
                lateStop = new DebugStopInfo(fixture.Path, 1, 1, "Script", "Script", 0, [], [], [])
                    { StopId = 42, IsAttachedRunspace = change == "attached breakpoint" };
                original.Publish(new DebuggerStoppedEvent(lateStop, DateTimeOffset.UtcNow));
                await UiTestHost.WaitForAsync(() => ReferenceEquals(lateStop, runspace.CurrentDebuggerStop));
            }
            else if (change == "natural completion")
            {
                original.Finish(stopped: false);
                await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
            }
            else if (peer is not null)
            {
                vm.SelectedRunspace = peer;
                vm.SelectedRunspace = runspace;
            }
            else if (change == "source edited")
            {
                document.Text += "# edit\n";
            }
            else
            {
                session.AcceptLaunchStop = false;
            }

            files.Release(Source);
            if (change == "local breakpoint")
            {
                Assert.Equal(launchId, await session.FirstLaunchStop.Task.WaitAsync(Timeout, token));
                Assert.True(runspace.IsWatchResumePending);
                Assert.False(vm.StartOrContinueDebugCommand.CanExecute(null));
                Assert.False(vm.StepIntoCommand.CanExecute(null));
                Assert.False(vm.ContinueDebugCommand.CanExecute(null));
                Assert.Same(original, Assert.Single(session.Launches));
                Assert.False(pending.IsCompleted);
                original.Publish(new DebuggerResumedEvent(DebugResumeActionKind.Stop, DateTimeOffset.UtcNow));
                original.Finish(stopped: true);
                await pending.WaitAsync(Timeout, token);
                Assert.Equal(launchId, Assert.Single(session.LaunchStopRequests));
                Assert.Equal(2, session.Launches.Count);
                var replacement = Assert.IsType<Guid>(session.Launches.Last().Request.DebugLaunchId);
                Assert.NotEqual(launchId, replacement);
            }
            else
            {
                await pending.WaitAsync(Timeout, token);
                Assert.Same(original, Assert.Single(session.Launches));
                if (change == "engine rejects")
                {
                    Assert.Equal(launchId, Assert.Single(session.LaunchStopRequests));
                    Assert.True(runspace.IsDebuggerRunning);
                }
                else
                {
                    Assert.Empty(session.LaunchStopRequests);
                }
                Assert.Same(lateStop, runspace.CurrentDebuggerStop);
                Assert.False(runspace.IsWatchResumePending);
            }
            Assert.Empty(session.StopRequests);
            if (peer is not null)
            {
                Assert.Empty(((ControlledSession)peer.Session).LaunchStopRequests);
                Assert.Empty(((ControlledSession)peer.Session).Launches);
            }
        }
        finally
        {
            files.Release(Source);
            foreach (var launch in session.Launches)
            {
                launch.Finish(stopped: true);
            }
        }
    }

    [AvaloniaTheory]
    [InlineData("runspace round trip")]
    [InlineData("source edited")]
    [InlineData("disk text changed")]
    public async Task RetiredSavedSourceVerificationDoesNotStopTheOriginalPause(string change)
    {
        using var fixture = new SavedScript();
        var files = new GatedWorkspaceFiles(fixture.Path);
        await using var shell = await LaunchAsync(fixture, files);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        RunspaceTabViewModel? peer = null;
        if (change == "runspace round trip")
        {
            await vm.NewRunspaceCommand.ExecuteAsync(null);
            peer = Assert.Single(vm.Runspaces, candidate => !ReferenceEquals(candidate, runspace));
            vm.SelectedRunspace = runspace;
        }

        var (document, session, original, stop) = await PauseSavedLaunchAsync(vm, runspace, fixture.Path);
        IAsyncRelayCommand command = vm.RestartDebugCommand;
        Assert.True(command.CanExecute(null));
        var token = TestContext.Current.CancellationToken;

        files.Arm();
        var pending = command.ExecuteAsync(null);
        try
        {
            Assert.False(await files.Entered.Task.WaitAsync(Timeout, token));
            Assert.False(pending.IsCompleted);
            Assert.Empty(session.StopRequests);
            Assert.Same(stop, runspace.CurrentDebuggerStop);

            if (peer is not null)
            {
                vm.SelectedRunspace = peer;
                Assert.Same(peer, vm.SelectedRunspace);
                Assert.False(command.CanExecute(null));
                vm.SelectedRunspace = runspace;
                Assert.Same(runspace, vm.SelectedRunspace);
                Assert.Same(document, vm.SelectedDocument);
            }
            else if (change == "source edited")
            {
                document.Text += "# editor change\n";
                Assert.True(document.IsDirty);
            }

            files.Release(change == "disk text changed" ? Source + "# different disk contents\n" : Source);
            var settled = await Task.WhenAny(pending, session.FirstStop.Task).WaitAsync(Timeout, token);
            Assert.Same(pending, settled);
            await pending.WaitAsync(Timeout, token);

            Assert.Equal(1, files.ReadCount);
            Assert.Empty(session.StopRequests);
            Assert.Same(original, Assert.Single(session.Launches));
            Assert.True(runspace.IsBusy);
            Assert.True(runspace.IsDebuggerStopped);
            Assert.False(runspace.IsWatchResumePending);
            Assert.Same(stop, runspace.CurrentDebuggerStop);
            if (peer is not null)
            {
                var peerSession = (ControlledSession)peer.Session;
                Assert.Empty(peerSession.StopRequests);
                Assert.Empty(peerSession.Launches);
            }
        }
        finally
        {
            files.Release(Source);
            original.Finish(stopped: true);
        }
    }

    [AvaloniaFact]
    public async Task DuplicateRestartDoesNotVerifyTwiceOrRelaunchBeforePreviousDeliveryCompletes()
    {
        using var fixture = new SavedScript();
        var files = new GatedWorkspaceFiles(fixture.Path);
        await using var shell = await LaunchAsync(fixture, files);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var (_, session, original, stop) = await PauseSavedLaunchAsync(vm, runspace, fixture.Path);
        var delivery = Assert.IsType<RestartableDebugDelivery>(runspace.RestartableDebugDelivery);
        session.PreviousDeliveryCompleted = () => delivery.Completion.Task.IsCompletedSuccessfully && delivery.Completion.Task.Result;
        IAsyncRelayCommand command = vm.RestartDebugCommand;
        Assert.True(command.CanExecute(null));
        var token = TestContext.Current.CancellationToken;

        files.Arm();
        var pending = command.ExecuteAsync(null);
        try
        {
            Assert.False(await files.Entered.Task.WaitAsync(Timeout, token));
            Assert.False(command.CanExecute(null));
            Assert.Empty(session.StopRequests);
            var duplicateDuringVerification = command.ExecuteAsync(null);

            files.Release(Source);
            var request = await session.FirstStop.Task.WaitAsync(Timeout, token);
            Assert.Equal(new StopRequest(DebugResumeActionKind.Stop, stop.StopId), request);
            Assert.Same(original, Assert.Single(session.Launches));

            // The stop was accepted, but the original execution still owns its event delivery.
            original.Publish(new DebuggerResumedEvent(DebugResumeActionKind.Stop, DateTimeOffset.UtcNow));
            await UiTestHost.WaitForAsync(() => !runspace.IsDebuggerStopped);
            Assert.True(runspace.IsBusy);
            Assert.False(pending.IsCompleted);
            Assert.False(delivery.Completion.Task.IsCompleted);
            Assert.False(command.CanExecute(null));
            var duplicateDuringDelivery = command.ExecuteAsync(null);
            Assert.Same(original, Assert.Single(session.Launches));
            Assert.Single(session.StopRequests);
            Assert.Equal(1, files.ReadCount);

            original.Finish(stopped: true);
            await Task.WhenAll(pending, duplicateDuringVerification, duplicateDuringDelivery).WaitAsync(Timeout, token);
            await UiTestHost.WaitForAsync(() => session.Launches.Count >= 2);
            Assert.Collection(session.Launches,
                launch => Assert.Same(original, launch),
                launch =>
                {
                    Assert.True(launch.PreviousDeliveryCompleted is true);
                    AssertSavedLaunch(launch.Request, fixture.Path);
                });
            Assert.Single(session.StopRequests);
            Assert.Equal(1, files.ReadCount);
        }
        finally
        {
            files.Release(Source);
            original.Finish(stopped: true);
        }
    }

    [AvaloniaFact]
    public async Task RunspaceRoundTripAfterStopDoesNotRelaunchWhenOldDeliveryCompletes()
    {
        using var fixture = new SavedScript();
        var files = new GatedWorkspaceFiles(fixture.Path);
        await using var shell = await LaunchAsync(fixture, files);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var peer = Assert.Single(vm.Runspaces, candidate => !ReferenceEquals(candidate, runspace));
        vm.SelectedRunspace = runspace;
        var (document, session, original, stop) = await PauseSavedLaunchAsync(vm, runspace, fixture.Path);
        var delivery = Assert.IsType<RestartableDebugDelivery>(runspace.RestartableDebugDelivery);
        var peerSession = (ControlledSession)peer.Session;
        var command = vm.RestartDebugCommand;
        Assert.True(command.CanExecute(null));
        var token = TestContext.Current.CancellationToken;

        files.Arm();
        var pending = command.ExecuteAsync(null);
        try
        {
            Assert.False(await files.Entered.Task.WaitAsync(Timeout, token));
            files.Release(Source);
            Assert.Equal(new StopRequest(DebugResumeActionKind.Stop, stop.StopId),
                await session.FirstStop.Task.WaitAsync(Timeout, token));
            original.Publish(new DebuggerResumedEvent(DebugResumeActionKind.Stop, DateTimeOffset.UtcNow));
            await UiTestHost.WaitForAsync(() => !runspace.IsDebuggerStopped);
            Assert.False(pending.IsCompleted);
            Assert.True(runspace.IsBusy);
            Assert.False(delivery.Completion.Task.IsCompleted);

            vm.SelectedRunspace = peer;
            Assert.Same(peer, vm.SelectedRunspace);
            vm.SelectedRunspace = runspace;
            Assert.Same(runspace, vm.SelectedRunspace);
            Assert.Same(document, vm.SelectedDocument);
            Assert.False(delivery.Completion.Task.IsCompleted);

            original.Finish(stopped: true);
            Assert.True(await delivery.Completion.Task.WaitAsync(Timeout, token));
            await pending.WaitAsync(Timeout, token);
            Assert.False(runspace.IsBusy);
            Assert.Null(runspace.CurrentDebuggerStop);
            Assert.Same(original, Assert.Single(session.Launches));
            Assert.Single(session.StopRequests);
            Assert.Empty(peerSession.Launches);
            Assert.Empty(peerSession.StopRequests);
            Assert.False(command.CanExecute(null));
        }
        finally
        {
            files.Release(Source);
            original.Finish(stopped: true);
        }
    }

    private static Task<UiShellHandle> LaunchAsync(SavedScript fixture, GatedWorkspaceFiles files) =>
        UiTestHost.LaunchMainWindowAsync(artifactRoot: fixture.DirectoryPath, configureServices: services =>
        {
            services.AddSingleton<IWorkspaceFileService>(files);
            services.AddSingleton<IPowerShellSessionManager>(_ => new ControlledSessions());
        });

    private static async Task<(DocumentTabViewModel Document, ControlledSession Session, Launch Launch, DebugStopInfo Stop)>
        PauseSavedLaunchAsync(MainWindowViewModel vm, RunspaceTabViewModel runspace, string path)
    {
        await vm.OpenDocumentFromPathAsync(path, TestContext.Current.CancellationToken);
        var document = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
        Assert.Equal(path, document.SourcePath);
        Assert.False(document.IsDirty);
        Assert.Equal(Source, document.Text);
        var session = (ControlledSession)runspace.Session;

        await vm.DebugDocumentCommand.ExecuteAsync(null);
        var launch = Assert.Single(session.Launches);
        AssertSavedLaunch(launch.Request, path);
        var stop = new DebugStopInfo(path, 1, 1, "Script", "Script", 0, [], [], []) { StopId = 41 };
        launch.Publish(new DebuggerStoppedEvent(stop, DateTimeOffset.UtcNow));
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && ReferenceEquals(stop, runspace.CurrentDebuggerStop));
        Assert.True(runspace.IsBusy);
        Assert.Same(document, vm.SelectedDocument);
        return (document, session, launch, stop);
    }

    private static void AssertSavedLaunch(ExecutionRequest request, string path)
    {
        Assert.Equal(ExecutionKind.File, request.Kind);
        Assert.True(request.StartInDebugger);
        Assert.Equal(path, request.SourcePath);
        Assert.Equal(Source, request.ExpectedSavedFileText);
        Assert.Null(request.FileTextOverride);
        Assert.NotEqual(Guid.Empty, Assert.IsType<Guid>(request.DebugLaunchId));
    }

    private sealed class SavedScript : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-restart-race-");

        public SavedScript()
        {
            Path = System.IO.Path.Combine(_directory.FullName, "original.ps1");
            File.WriteAllText(Path, Source);
        }

        public string DirectoryPath => _directory.FullName;
        public string Path { get; }
        public void Dispose() => _directory.Delete(recursive: true);
    }

    private sealed class GatedWorkspaceFiles(string path) : IWorkspaceFileService
    {
        private readonly WorkspaceFileService _files = new();
        private readonly TaskCompletionSource<string> _reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _armed;
        private int _reads;

        public TaskCompletionSource<bool> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int ReadCount => Volatile.Read(ref _reads);
        public void Arm() => Volatile.Write(ref _armed, 1);
        public void Release(string text) => _reply.TrySetResult(text);

        public Task<string> ReadAllTextAsync(string filePath, CancellationToken cancellationToken = default)
        {
            if (Volatile.Read(ref _armed) == 0 || filePath != path)
            {
                return _files.ReadAllTextAsync(filePath, cancellationToken);
            }

            // A file read may finish after cancellation; the reply must still be checked against the launch.
            Interlocked.Increment(ref _reads);
            Entered.TrySetResult(Dispatcher.UIThread.CheckAccess());
            return _reply.Task;
        }

        public Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string directoryPath, CancellationToken cancellationToken = default) =>
            _files.GetEntriesAsync(directoryPath, cancellationToken);

        public Task WriteAllTextAsync(string filePath, string content, CancellationToken cancellationToken = default) =>
            _files.WriteAllTextAsync(filePath, content, cancellationToken);

        public Task<WorkspaceFileWriteResult> WriteExistingTextIfUnchangedAsync(string filePath, string expectedText, string content,
            CancellationToken cancellationToken = default) =>
            _files.WriteExistingTextIfUnchangedAsync(filePath, expectedText, content, cancellationToken);

        public Task CreateNewTextAsync(string filePath, string content, CancellationToken cancellationToken = default) =>
            _files.CreateNewTextAsync(filePath, content, cancellationToken);
    }

    internal sealed record StopRequest(DebugResumeActionKind Action, long? StopId);

    internal sealed class Launch(ExecutionRequest request, bool? previousDeliveryCompleted)
    {
        private readonly Channel<SessionEvent> _events = Channel.CreateUnbounded<SessionEvent>();
        public ExecutionRequest Request { get; } = request;
        public bool? PreviousDeliveryCompleted { get; } = previousDeliveryCompleted;
        public ChannelReader<SessionEvent> Reader => _events.Reader;
        public void Publish(SessionEvent value) => Assert.True(_events.Writer.TryWrite(value));

        public void Finish(bool stopped)
        {
            _events.Writer.TryWrite(new ExecutionCompletedEvent(new(Request.ScriptText, stopped, [], []), DateTimeOffset.UtcNow));
            _events.Writer.TryComplete();
        }
    }

    private sealed class ControlledSessions : IPowerShellSessionManager
    {
        private readonly List<IPowerShellSession> _sessions = [];

        public Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken = default)
        {
            var session = DispatchProxy.Create<IPowerShellSession, ControlledSession>();
            ((ControlledSession)session).Name = name;
            _sessions.Add(session);
            return Task.FromResult(session);
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var session in _sessions)
            {
                await session.DisposeAsync();
            }
        }
    }

    public class ControlledSession : DispatchProxy
    {
        internal string Name { get; set; } = null!;
        internal ConcurrentQueue<Launch> Launches { get; } = new();
        internal ConcurrentQueue<StopRequest> StopRequests { get; } = new();
        internal ConcurrentQueue<Guid> LaunchStopRequests { get; } = new();
        internal TaskCompletionSource<StopRequest> FirstStop { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<Guid> FirstLaunchStop { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool AcceptLaunchStop { get; set; } = true;
        internal Func<bool>? PreviousDeliveryCompleted { get; set; }

        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name switch
        {
            "get_Name" => Name,
            "get_ActiveLocalRunspaceId" => null,
            "get_WorkspaceBreakpointsMuted" => false,
            nameof(IPowerShellSession.GetBreakpointSnapshot) => Array.Empty<BreakpointInfo>(),
            nameof(IPowerShellSession.GetDrivesAsync) or nameof(IPowerShellSession.GetChildrenAsync) =>
                Task.FromResult<IReadOnlyList<ProviderEntry>>([]),
            nameof(IPowerShellSession.GetPromptTextAsync) => Task.FromResult("PS> "),
            nameof(IPowerShellSession.ParseAsync) => Task.FromResult<IReadOnlyList<ParseIssue>>([]),
            nameof(IPowerShellSession.CompleteAsync) or nameof(IPowerShellSession.CompletePausedDebuggerAsync) =>
                Task.FromResult<IReadOnlyList<CompletionItem>>([]),
            nameof(IPowerShellSession.ExecuteAsync) when arguments is [ExecutionRequest request, CancellationToken] => Start(request),
            nameof(IPowerShellSession.TryResumeDebuggerAsync) when arguments is [DebugResumeActionKind action, long id, CancellationToken] =>
                Task.FromResult(RecordStop(action, id)),
            nameof(IPowerShellSession.TryStopDebugLaunchAsync) when arguments is [Guid id, CancellationToken] =>
                Task.FromResult(RecordLaunchStop(id)),
            nameof(IPowerShellSession.ResumeDebuggerAsync) when arguments is [DebugResumeActionKind action, CancellationToken] =>
                Task.FromResult(RecordStop(action, null)),
            nameof(IPowerShellSession.StopAsync) => Task.FromResult(RecordStop(DebugResumeActionKind.Stop, null)),
            nameof(IPowerShellSession.DisposeAsync) => Close(),
            _ => throw new NotSupportedException(method?.Name)
        };

        private Task<ChannelReader<SessionEvent>> Start(ExecutionRequest request)
        {
            var launch = new Launch(request, PreviousDeliveryCompleted?.Invoke());
            Launches.Enqueue(launch);
            launch.Publish(new ExecutionStartedEvent(request.ScriptText, DateTimeOffset.UtcNow));
            return Task.FromResult(launch.Reader);
        }

        private bool RecordStop(DebugResumeActionKind action, long? stopId)
        {
            var request = new StopRequest(action, stopId);
            StopRequests.Enqueue(request);
            FirstStop.TrySetResult(request);
            return true;
        }

        private bool RecordLaunchStop(Guid id)
        {
            LaunchStopRequests.Enqueue(id);
            FirstLaunchStop.TrySetResult(id);
            return AcceptLaunchStop;
        }

        private ValueTask Close()
        {
            foreach (var launch in Launches)
            {
                launch.Finish(stopped: true);
            }

            return ValueTask.CompletedTask;
        }
    }
}
