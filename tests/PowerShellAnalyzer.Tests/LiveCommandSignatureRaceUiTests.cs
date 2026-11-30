using System.Collections.Concurrent;
using System.Reflection;
using System.Threading.Channels;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class LiveCommandSignatureRaceUiTests : IDisposable
{
    private const string Prefix = "$null; ";
    private const string Command = "Get-PsaSignature";
    private const string FirstArgument = Prefix + Command + " -First one";
    private const string Suffix = " -Second two";
    private const string Draft = FirstArgument + Suffix;
    private readonly DirectoryInfo _artifacts = Directory.CreateTempSubdirectory("psa-command-signature-race-");

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditAndCaretRefreshRejectCanceledReplyAndRetainCompatibleManualSet(bool staleRepliesFirst)
    {
        await using var shell = await LaunchAsync();
        var session = Session(Assert.Single(shell.ViewModel.Runspaces));
        var console = new CommandConsole(shell.Window);
        console.SetDraft(Draft, FirstArgument.Length);
        console.RequestSignature();
        var initial = await session.NextAsync(Draft, FirstArgument.Length);
        await initial.ReplyAsync("First", 0, "ByName", "Detailed");
        await console.WaitForSignatureAsync("First", "ByName");

        console.Press(Key.PageDown, PhysicalKey.PageDown);
        await console.WaitForSignatureAsync("First", "Detailed");
        Assert.Equal(FirstArgument.Length, console.Box.CaretIndex);

        var edited = FirstArgument[..^1] + Suffix;
        console.Press(Key.Back, PhysicalKey.Backspace);
        Assert.Equal(edited, console.Box.Text);
        var stale = await session.NextAsync(edited, FirstArgument.Length - 1);
        Assert.False(stale.Token.IsCancellationRequested);

        console.Press(Key.End, PhysicalKey.End);
        Assert.Equal(edited.Length, console.Box.CaretIndex);
        var latest = await session.NextAsync(edited, edited.Length);
        Assert.True(stale.Token.IsCancellationRequested);
        Assert.False(latest.Token.IsCancellationRequested);

        if (staleRepliesFirst)
        {
            await stale.ReplyAsync("First", 0, "StaleOnly");
            Assert.NotEqual("StaleOnly", console.Signature?.SetName);
            Assert.False(latest.Token.IsCancellationRequested);
        }

        // The backend now prefers ByName; the manually selected Detailed set moved to index 0.
        await latest.ReplyAsync("Second", 1, "Detailed", "ByName");
        await console.WaitForSignatureAsync("Second", "Detailed");
        if (!staleRepliesFirst)
        {
            await stale.ReplyAsync("First", 0, "StaleOnly");
            Assert.True(console.Popup.IsOpen);
            Assert.Equal(("-Second", "Detailed"), (console.Signature?.ActiveParameterLabel, console.Signature?.SetName));
        }

        console.Press(Key.Left, PhysicalKey.ArrowLeft);
        var incompatible = await session.NextAsync(edited, edited.Length - 1);
        await incompatible.ReplyAsync("Second", 0, "ByName");
        await console.WaitForSignatureAsync("Second", "ByName");
        Assert.True(console.Box.IsFocused);
        Assert.Equal(edited, console.Box.Text);
        Assert.Equal(edited.Length - 1, console.Box.CaretIndex);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DebugConsoleDiscardsRefreshReplyAfterStopOrSelectedFrameChanges(bool replaceStop)
    {
        await using var shell = await LaunchAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var session = Session(runspace);
        var console = new CommandConsole(shell.Window);
        runspace.CommandText = "Start-PsaFixture";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        var leaf = new DebugCallStackFrameInfo(0, "Leaf", "", 1, 1, "Leaf", []) { HasVerifiedLocalScope = true };
        var caller = new DebugCallStackFrameInfo(1, "Caller", "", 2, 1, "Caller", []);
        var firstStop = new DebugStopInfo("", 1, 1, "Leaf", "Leaf", 0, [], [leaf, caller], []) { StopId = 1 };
        session.Publish(firstStop);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.CurrentDebuggerStop, firstStop) &&
            runspace.SelectedCallStackFrame?.Index == 0 && !runspace.IsApplyingDebuggerStop);

        var stale = await StartCaretRefreshAsync(console, session, firstStop);
        Assert.False(stale.Token.IsCancellationRequested);

        var currentStop = firstStop;
        if (replaceStop)
        {
            currentStop = firstStop with { StopId = 2 };
            session.Publish(currentStop);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.CurrentDebuggerStop, currentStop) &&
                runspace.SelectedCallStackFrame?.Index == 0 && !runspace.IsApplyingDebuggerStop);
        }
        else
        {
            var activeFrame = runspace.SelectedCallStackFrame;
            runspace.SelectedCallStackFrame = Assert.Single(runspace.CallStackFrames, frame => frame.Index == 1);
            Assert.True(stale.Token.IsCancellationRequested);
            runspace.SelectedCallStackFrame = activeFrame;
        }

        Assert.True(stale.Token.IsCancellationRequested);
        await stale.ReplyAsync("First", 0, "StaleOnly");
        console.AssertClosed();

        // Keep the same text and caret so only the debugger context distinguishes the requests.
        Assert.Equal((Draft, Draft.Length), (console.Box.Text, console.Box.CaretIndex));
        Assert.True(console.Box.Focus());
        console.RequestSignature();
        var latest = await session.NextAsync(Draft, Draft.Length, currentStop);
        await latest.ReplyAsync("Second", 0, "CurrentStop");
        await console.WaitForSignatureAsync("Second", "CurrentStop");
        Assert.Equal("Stopped frame", console.Signature!.Origin);
    }

    [AvaloniaFact]
    public async Task SwitchingRunspacesRejectsAnOldRefreshReplyForTheSameDraftAndCaret()
    {
        await using var shell = await LaunchAsync();
        var first = Assert.Single(shell.ViewModel.Runspaces);
        await shell.ViewModel.NewRunspaceCommand.ExecuteAsync(null);
        var second = Assert.Single(shell.ViewModel.Runspaces, runspace => !ReferenceEquals(runspace, first));
        var console = new CommandConsole(shell.Window);

        shell.ViewModel.SelectedRunspace = first;
        var stale = await StartCaretRefreshAsync(console, Session(first));
        Assert.False(stale.Token.IsCancellationRequested);

        shell.ViewModel.SelectedRunspace = second;
        Assert.True(stale.Token.IsCancellationRequested);
        console.AssertClosed();
        console.SetDraft(Draft, Draft.Length);
        console.RequestSignature();
        var latest = await Session(second).NextAsync(Draft, Draft.Length);
        await latest.ReplyAsync("Second", 0, "CurrentRunspace");
        await console.WaitForSignatureAsync("Second", "CurrentRunspace");

        await stale.ReplyAsync("First", 0, "StaleOnly");
        Assert.True(console.Popup.IsOpen);
        Assert.Equal("CurrentRunspace", console.Signature?.SetName);
    }

    public void Dispose() => _artifacts.Delete(recursive: true);

    private Task<UiShellHandle> LaunchAsync() => UiTestHost.LaunchMainWindowAsync(_artifacts.FullName,
        services => services.AddSingleton<IPowerShellSessionManager>(new ControlledSessions()));

    private static ControlledSession Session(RunspaceTabViewModel runspace) =>
        Assert.IsAssignableFrom<ControlledSession>(runspace.Session);

    private static async Task<PendingSignature> StartCaretRefreshAsync(CommandConsole console, ControlledSession session,
        DebugStopInfo? stop = null)
    {
        console.SetDraft(Draft, FirstArgument.Length);
        console.RequestSignature();
        var initial = await session.NextAsync(Draft, FirstArgument.Length, stop);
        await initial.ReplyAsync("First", 0, "Initial");
        await console.WaitForSignatureAsync("First", "Initial");

        console.Press(Key.End, PhysicalKey.End);
        Assert.Equal(Draft.Length, console.Box.CaretIndex);
        return await session.NextAsync(Draft, Draft.Length, stop);
    }

    private sealed class CommandConsole(Window window)
    {
        private readonly RunspaceWorkspaceView _workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;

        public TextBox Box => _workspace.FindControl<TextBox>("CommandBox")!;
        public Popup Popup => _workspace.FindControl<Popup>("CommandSignaturePopup")!;
        private CommandSignatureCard Card => _workspace.FindControl<CommandSignatureCard>("ReplSignatureCard")!;
        public CommandSignatureViewModel? Signature => Card.DataContext as CommandSignatureViewModel;

        public void SetDraft(string text, int caret)
        {
            Assert.True(Box.Focus());
            Box.Text = text;
            Box.CaretIndex = caret;
        }

        public void Press(Key key, PhysicalKey physicalKey) => window.KeyPress(key, RawInputModifiers.None, physicalKey, null);

        public void RequestSignature() =>
            window.KeyPress(Key.Space, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.Space, null);

        public Task WaitForSignatureAsync(string parameter, string set) => UiTestHost.WaitForAsync(() =>
            Popup.IsOpen && Signature is { } signature && signature.ActiveParameterLabel == "-" + parameter && signature.SetName == set);

        public void AssertClosed()
        {
            Assert.False(Popup.IsOpen);
            Assert.Null(Card.DataContext);
        }
    }

    internal sealed record PendingSignature(string Text, int Caret, DebugStopInfo? Stop, CancellationToken Token)
    {
        // The backend deliberately ignores cancellation so the view must discard a successful late reply.
        public TaskCompletionSource<CommandSignatureHelp?> Reply { get; } = new();

        public async Task ReplyAsync(string activeParameter, int selectedIndex, params string[] setNames)
        {
            Dispatcher.UIThread.VerifyAccess();
            var sets = setNames.Select(name => new CommandSignatureSet(name, Command + " [-First <String>] [-Second <String>]",
                name == "ByName", activeParameter,
                [new("First", "String", false, null, false), new("Second", "String", false, null, false)])).ToArray();
            Reply.SetResult(new(Command, Command, null, sets, selectedIndex,
                Stop is null ? CommandSignatureSource.Runspace : CommandSignatureSource.DebuggerFrame)
            {
                InvocationStartOffset = Prefix.Length
            });
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        }
    }

    private sealed class ControlledSessions : IPowerShellSessionManager
    {
        private readonly ConcurrentBag<IPowerShellSession> _sessions = new();

        public Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken)
        {
            var session = DispatchProxy.Create<IPowerShellSession, ControlledSession>();
            ((ControlledSession)(object)session).Name = name;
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
        private readonly Channel<SessionEvent> _events = Channel.CreateUnbounded<SessionEvent>();
        private readonly Channel<PendingSignature> _requests = Channel.CreateUnbounded<PendingSignature>();
        private readonly ConcurrentBag<PendingSignature> _replies = new();
        internal string Name { get; set; } = null!;

        internal async Task<PendingSignature> NextAsync(string text, int caret, DebugStopInfo? stop = null)
        {
            var testToken = TestContext.Current.CancellationToken;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(testToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            PendingSignature pending;
            try
            {
                pending = await _requests.Reader.ReadAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!testToken.IsCancellationRequested)
            {
                throw new TimeoutException($"No signature request arrived for caret {caret} in '{text}'.");
            }

            Assert.Equal((text, caret), (pending.Text, pending.Caret));
            Assert.Same(stop, pending.Stop);
            return pending;
        }

        internal void Publish(DebugStopInfo stop) =>
            Assert.True(_events.Writer.TryWrite(new DebuggerStoppedEvent(stop, DateTimeOffset.UtcNow)));

        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name switch
        {
            "get_Name" => Name,
            "get_ActiveLocalRunspaceId" => null,
            nameof(IPowerShellSession.GetBreakpointSnapshot) => Array.Empty<BreakpointInfo>(),
            nameof(IPowerShellSession.GetDrivesAsync) => Task.FromResult<IReadOnlyList<ProviderEntry>>([]),
            nameof(IPowerShellSession.GetPromptTextAsync) => Task.FromResult("PS> "),
            nameof(IPowerShellSession.ParseAsync) => Task.FromResult<IReadOnlyList<ParseIssue>>([]),
            nameof(IPowerShellSession.CompleteAsync) or nameof(IPowerShellSession.CompletePausedDebuggerAsync) =>
                Task.FromResult<IReadOnlyList<CompletionItem>>([]),
            nameof(IPowerShellSession.ExecuteAsync) => Task.FromResult(_events.Reader),
            nameof(IPowerShellSession.GetCommandSignatureHelpAsync) when arguments is [string text, int caret, CancellationToken token] =>
                Queue(text, caret, null, token),
            nameof(IPowerShellSession.GetPausedCommandSignatureHelpAsync) when arguments is [DebugStopInfo stop, string text, int caret, CancellationToken token] =>
                Queue(text, caret, stop, token),
            nameof(IPowerShellSession.DisposeAsync) => Close(),
            _ => throw new NotSupportedException(method?.Name)
        };

        private Task<CommandSignatureHelp?> Queue(string text, int caret, DebugStopInfo? stop, CancellationToken token)
        {
            var pending = new PendingSignature(text, caret, stop, token);
            _replies.Add(pending);
            Assert.True(_requests.Writer.TryWrite(pending));
            return pending.Reply.Task;
        }

        private ValueTask Close()
        {
            _events.Writer.TryComplete();
            foreach (var pending in _replies)
            {
                pending.Reply.TrySetResult(null);
            }

            return ValueTask.CompletedTask;
        }
    }
}
