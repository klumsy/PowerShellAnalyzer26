using System.Threading.Channels;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class OwnedScriptDebuggerHostPromptUiTests
{
    [AvaloniaFact]
    public async Task ClickingSendOnALinePromptRestoresPreviousDebuggerFocus()
    {
        using var script = new ScriptFile();
        var invocation = new PromptInvocation();
        await using var shell = await LaunchAsync(invocation);
        var (window, debugger, card) = await StartAsync(shell, script, invocation);
        var output = window.FindControl<TextBox>("OwnedDebugOutput")!;
        var input = card.FindControl<TextBox>("HostPromptInput")!;
        var send = card.FindControl<Button>("HostPromptSend")!;
        Assert.True(output.Focus());
        var prompt = new HostPromptRequest(Guid.NewGuid(), HostPromptKind.Text, "Private note", "", [], null);
        invocation.Request(prompt);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(debugger.PendingHostPrompt, prompt) && input.IsFocused);
        window.KeyTextInput("reviewed");
        window.KeyPress(Key.F5, RawInputModifiers.Shift, PhysicalKey.F5, null);
        window.KeyRelease(Key.F5, RawInputModifiers.Shift, PhysicalKey.F5, null);
        window.KeyPress(Key.F10, RawInputModifiers.None, PhysicalKey.F10, null);
        window.KeyRelease(Key.F10, RawInputModifiers.None, PhysicalKey.F10, null);
        Assert.Same(prompt, debugger.PendingHostPrompt);
        Assert.True(input.IsFocused);
        Assert.Empty(invocation.Replies);
        Assert.Empty(invocation.Cancels);
        Assert.True(send.Focus());
        Click(window, send);
        await UiTestHost.WaitForAsync(() => debugger.PendingHostPrompt is null && !card.IsEffectivelyVisible);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.True(output.IsFocused);
        var reply = Assert.Single(invocation.Replies);
        Assert.Equal(prompt.Id, reply.Id);
        Assert.Equal(new HostPromptResponse.Line("reviewed"), Assert.IsType<HostPromptResponse.Line>(reply.Response));
    }

    [AvaloniaFact]
    public async Task SendsBeforeFirstStopAndCancelsTheExactRunningRequestAtCompactSize()
    {
        using var script = new ScriptFile();
        var invocation = new PromptInvocation();
        await using var shell = await LaunchAsync(invocation);
        var (window, debugger, card) = await StartAsync(shell, script, invocation);
        var send = card.FindControl<Button>("HostPromptSend")!;
        var cancel = card.FindControl<Button>("HostPromptStop")!;
        var input = card.FindControl<TextBox>("HostPromptInput")!;
        var detach = window.FindControl<Button>("OwnedDebugDetach")!;
        var output = window.FindControl<TextBox>("OwnedDebugOutput")!;
        Assert.True(output.Focus());
        var first = new HostPromptRequest(Guid.NewGuid(), HostPromptKind.Structured, "Private parameters", "", [], null)
        {
            Fields = [new("Station", "Station", "", HostPromptFieldKind.Text, HasDefault: false, IsRequired: true)]
        };
        invocation.Request(first);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(debugger.PendingHostPrompt, first) &&
            card.IsEffectivelyVisible && card.IsKeyboardFocusWithin);
        Assert.Null(debugger.StopId);
        Assert.False(detach.IsEnabled);
        AssertWorkbenchHasNoPrompt(shell);
        var station = UiTestHost.FindRequiredDescendant<TextBox>(card, "HostPromptFieldInput0");
        Assert.True(station.IsFocused);
        window.KeyTextInput("North Array");
        Click(window, send);
        await UiTestHost.WaitForAsync(() => debugger.PendingHostPrompt is null && !card.IsEffectivelyVisible && output.IsFocused);
        var reply = Assert.Single(invocation.Replies);
        Assert.Equal(first.Id, reply.Id);
        Assert.Equal(new HostPromptFieldValue.Text("North Array"),
            Assert.Single(Assert.IsType<HostPromptResponse.Fields>(reply.Response).Values));
        Assert.Empty(invocation.Cancels);

        invocation.Emit(new DebuggerStoppedEvent(new(script.Path, 1, 1, "Script", "Script", 0, [], [], []) { StopId = 17 }, Now));
        await UiTestHost.WaitForAsync(() => debugger.StopId == 17 && debugger.CanResume);
        Click(window, window.FindControl<Button>("OwnedDebugContinue")!);
        await UiTestHost.WaitForAsync(() => debugger.StopId is null && debugger.CanDetach);
        Assert.Equal((17L, DebugResumeActionKind.Continue), Assert.Single(invocation.Resumes));

        var running = new HostPromptRequest(Guid.NewGuid(), HostPromptKind.Text, "Private note", "", [], null);
        invocation.Request(running);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(debugger.PendingHostPrompt, running) && input.IsFocused);
        invocation.Emit(new HostPromptClosedEvent(first.Id, Now));
        invocation.Emit(new ConsoleTextReceivedEvent("Delayed close delivered", Now));
        await UiTestHost.WaitForAsync(() => debugger.Output.Contains("Delayed close delivered", StringComparison.Ordinal));
        Assert.Same(running, debugger.PendingHostPrompt);
        Assert.True(input.IsFocused);
        Assert.False(detach.IsEnabled);
        await debugger.DetachAsync();
        Assert.Equal(0, invocation.DetachCalls);
        AssertWorkbenchHasNoPrompt(shell);

        window.KeyTextInput("discard this draft");
        Click(window, cancel);
        await UiTestHost.WaitForAsync(() => debugger.Status == "Stopped" && !card.IsEffectivelyVisible);
        Assert.Equal(running.Id, Assert.Single(invocation.Cancels));
        Assert.Single(invocation.Replies);
        Assert.Null(debugger.PendingHostPrompt);
        Assert.True(string.IsNullOrEmpty(input.Text));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BackgroundPromptKeepsWorkbenchFocusAndNativeCloseKeepsOnlyRequest(bool hideBeforePrompt)
    {
        using var script = new ScriptFile();
        var invocation = new PromptInvocation();
        await using var shell = await LaunchAsync(invocation);
        var (window, debugger, card) = await StartAsync(shell, script, invocation);
        var input = card.FindControl<TextBox>("HostPromptInput")!;
        var command = UiTestHost.FindRequiredDescendant<TextBox>(shell.Window, "CommandBox");

        if (hideBeforePrompt)
        {
            window.Close();
        }
        if (window.IsActive)
        {
            // Headless activation does not deactivate the previously active window.
            var platform = window.PlatformImpl!;
            Assert.IsType<Action>(platform.GetType().GetProperty("Deactivated")?.GetValue(platform))();
        }
        shell.Window.Activate();
        await UiTestHost.WaitForAsync(() => shell.Window.IsActive && !window.IsActive);
        Assert.True(command.Focus());
        var prompt = new HostPromptRequest(Guid.NewGuid(), HostPromptKind.SecureText, "Private token", "", [], null);
        invocation.Request(prompt);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(debugger.PendingHostPrompt, prompt));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Equal(!hideBeforePrompt, window.IsVisible);
        Assert.Equal(!hideBeforePrompt, card.IsEffectivelyVisible);
        Assert.False(window.IsActive);
        Assert.False(input.IsFocused);
        Assert.True(command.IsFocused);
        AssertWorkbenchHasNoPrompt(shell);

        if (!hideBeforePrompt)
        {
            window.Close();
        }
        Open(shell.Window, "ShowOwnedScriptDebuggerMenuItem");
        await UiTestHost.WaitForAsync(() => window.IsVisible && input.IsFocused);
        Assert.NotEqual(default, input.PasswordChar);
        window.KeyTextInput("synthetic unsent token");
        Assert.Equal("synthetic unsent token", input.Text);
        window.Close();
        await UiTestHost.WaitForAsync(() => !window.IsVisible);
        Assert.Same(prompt, debugger.PendingHostPrompt);
        Assert.False(invocation.OwnerToken.IsCancellationRequested);
        Assert.False(invocation.Disposed.Task.IsCompleted);
        Assert.True(string.IsNullOrEmpty(input.Text));

        Open(shell.Window, "ShowOwnedScriptDebuggerMenuItem");
        // X11 can restore the tool's previous control after Show, while the prompt focus is queued.
        Assert.True(window.FindControl<Button>("OwnedDebugHide")!.Focus());
        await UiTestHost.WaitForAsync(() => window.IsVisible && input.IsFocused);
        Assert.Same(window, Assert.Single(shell.Window.OwnedWindows.OfType<OwnedScriptDebuggerWindow>()));
        Assert.Same(prompt, debugger.PendingHostPrompt);
        Assert.True(string.IsNullOrEmpty(input.Text));

        window.KeyTextInput("fresh unsent token");
        Assert.Equal("fresh unsent token", input.Text);
        shell.Window.Close();
        await UiTestHost.WaitForAsync(() => !shell.Window.IsVisible && !window.IsVisible && invocation.Disposed.Task.IsCompleted);
        Assert.True(invocation.OwnerToken.IsCancellationRequested);
        Assert.Null(debugger.PendingHostPrompt);
        Assert.True(string.IsNullOrEmpty(input.Text));
        Assert.Empty(invocation.Replies);
        Assert.Empty(invocation.Cancels);
    }

    private static DateTimeOffset Now => DateTimeOffset.UtcNow;

    private static Task<UiShellHandle> LaunchAsync(PromptInvocation invocation) =>
        UiTestHost.LaunchMainWindowAsync(configureServices: services => services.AddSingleton<IOwnedScriptDebugLauncher>(invocation));

    private static async Task<(OwnedScriptDebuggerWindow Window, OwnedScriptDebuggerViewModel Debugger, HostPromptCard Card)>
        StartAsync(UiShellHandle shell, ScriptFile script, PromptInvocation invocation)
    {
        await shell.ViewModel.OpenDocumentFromPathAsync(script.Path, TestContext.Current.CancellationToken);
        Open(shell.Window, "StartOwnedScriptDebuggerMenuItem");
        var window = Assert.Single(shell.Window.OwnedWindows.OfType<OwnedScriptDebuggerWindow>());
        var debugger = Assert.IsType<OwnedScriptDebuggerViewModel>(window.DataContext);
        var card = window.FindControl<HostPromptCard>("OwnedDebugHostPrompt");
        Assert.NotNull(card);
        window.Width = 700;
        window.Height = window.MinHeight;
        debugger.CopyWorkspaceBreakpoints = false;
        var launch = window.FindControl<Button>("OwnedDebugLaunch")!;
        await UiTestHost.WaitForAsync(() => window.ClientSize == new Size(700, window.MinHeight) && launch.Bounds.Width > 0);
        Click(window, launch);
        await UiTestHost.WaitForAsync(() => invocation.Started.Task.IsCompleted);
        return (window, debugger, card);
    }

    private static void AssertWorkbenchHasNoPrompt(UiShellHandle shell)
    {
        Assert.All(shell.ViewModel.Runspaces, runspace => Assert.Null(runspace.PendingHostPrompt));
        Assert.False(UiTestHost.FindRequiredDescendant<HostPromptCard>(shell.Window, "RunspaceHostPrompt").IsEffectivelyVisible);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<PathIcon>(), icon => icon.IsEffectivelyVisible &&
            AutomationProperties.GetName(icon) == "Waiting for PowerShell input");
    }

    private static void Open(MainWindow window, string name) =>
        window.FindControl<MenuItem>(name)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static void Click(Window window, Control control)
    {
        Assert.True(control.IsEffectivelyVisible && control.IsEffectivelyEnabled);
        var position = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(position);
        window.MouseDown(position, MouseButton.Left);
        window.MouseUp(position, MouseButton.Left);
    }

    private sealed class ScriptFile : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("psa-owned-prompt");
        public string Path { get; }

        public ScriptFile()
        {
            Path = System.IO.Path.Combine(_root.FullName, "Private.ps1");
            File.WriteAllText(Path, "'fixture'\n");
        }

        public void Dispose() => _root.Delete(recursive: true);
    }

    private sealed class PromptInvocation : IOwnedScriptDebugLauncher, IOwnedScriptDebugInvocation
    {
        private readonly Channel<SessionEvent> _events = Channel.CreateUnbounded<SessionEvent>();
        private Guid? _pending;
        public ChannelReader<SessionEvent> Events => _events.Reader;
        public CancellationToken OwnerToken { get; private set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<(Guid Id, HostPromptResponse Response)> Replies { get; } = [];
        public List<Guid> Cancels { get; } = [];
        public List<(long StopId, DebugResumeActionKind Action)> Resumes { get; } = [];
        public int DetachCalls { get; private set; }

        public Task<IOwnedScriptDebugInvocation> LaunchAsync(string sourcePath, string expectedSource,
            IReadOnlyList<OwnedScriptBreakpoint> breakpoints, CancellationToken ownerCancellation)
        {
            OwnerToken = ownerCancellation;
            Emit(new ExecutionStartedEvent(sourcePath, Now));
            Started.SetResult();
            return Task.FromResult<IOwnedScriptDebugInvocation>(this);
        }

        public void Request(HostPromptRequest prompt)
        {
            Assert.Null(_pending);
            _pending = prompt.Id;
            Emit(new HostPromptRequestedEvent(prompt, Now));
        }

        public void Emit(SessionEvent sessionEvent) => Assert.True(_events.Writer.TryWrite(sessionEvent));

        public bool TryReplyToHostPrompt(Guid requestId, HostPromptResponse response)
        {
            Replies.Add((requestId, response));
            return CloseRequest(requestId);
        }

        public Task<bool> TryCancelHostPromptAsync(Guid requestId)
        {
            Cancels.Add(requestId);
            var stopped = CloseRequest(requestId);
            if (stopped)
            {
                Emit(new ExecutionCompletedEvent(new("Private.ps1", true, [], []), Now));
                _events.Writer.TryComplete();
            }
            return Task.FromResult(stopped);
        }

        private bool CloseRequest(Guid requestId)
        {
            if (_pending != requestId)
            {
                return false;
            }
            _pending = null;
            Emit(new HostPromptClosedEvent(requestId, Now));
            return true;
        }

        public Task<bool> TryResumeAsync(long stopId, DebugResumeActionKind action)
        {
            Resumes.Add((stopId, action));
            Emit(new DebuggerResumedEvent(action, Now));
            return Task.FromResult(true);
        }

        public Task<bool> TryDetachAsync(long? stopId)
        {
            DetachCalls++;
            return Task.FromResult(false);
        }

        public ValueTask DisposeAsync()
        {
            _events.Writer.TryComplete();
            Disposed.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }
}
