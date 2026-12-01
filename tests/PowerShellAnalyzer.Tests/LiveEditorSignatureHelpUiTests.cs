using System.Collections.Concurrent;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class LiveEditorSignatureHelpUiTests
{
    [AvaloniaFact]
    public async Task AFormerOpenerReplyCannotShowAfterReturningToTheSameCaret()
    {
        var sessions = new ControlledSignatureSessions();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IPowerShellSessionManager>(sessions));
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        const string draft = "[Math]::Max";
        editor.Text = draft;
        editor.CaretOffset = draft.Length;
        Assert.True(view.FocusEditor());
        shell.Window.KeyTextInput("(");
        var method = await sessions.NextAsync();
        Assert.Equal((draft + "(", draft.Length + 1), (method.Text, method.Caret));
        Assert.True(view.IsMethodOpeningSignaturePending);
        Assert.Null(FindCard(view));
        Press(shell, Key.Left, PhysicalKey.ArrowLeft);
        Press(shell, Key.Right, PhysicalKey.ArrowRight);
        Assert.Equal(method.Caret, editor.CaretOffset);
        Assert.True(method.Token.IsCancellationRequested);
        method.Reply.SetResult(new CommandSignatureHelp("Max", "Max", "System.Math",
            [new("Max", "static int Max(int val1, int val2)", false, "val1", [new("val1", "int", true, 0, false)])])
        { IsDotNetMethod = true, InvocationStartOffset = 0, InvocationNameEndOffset = method.Caret });
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Null(FindCard(view));
        Assert.Equal(draft + "(", editor.Text);
    }

    [AvaloniaFact]
    public async Task SdkCardTracksPhysicalEditsAndCaretMovesOnlyWithinTheInvokedCommand()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        var document = Assert.Single(shell.ViewModel.Documents);
        const string nameArgument = "Get-Process -Name 'pwsh'";
        const string suffix = " -Module\nGet-Process -Na";
        const string edited = "Get-Process -Name 'pws'" + suffix;
        editor.Text = edited;
        editor.CaretOffset = nameArgument.Length - 2;
        Assert.True(view.FocusEditor());

        shell.Window.KeyTextInput("h");
        Assert.Equal(nameArgument + suffix, editor.Text);
        Assert.Equal(nameArgument.Length - 1, editor.CaretOffset);
        await UiTestHost.WaitForAsync(() => document.ParseSummary == "Parse succeeded.");
        Assert.Null(FindCard(view));
        RequestSignature(shell);
        await UiTestHost.WaitForAsync(() => ActiveParameter(FindCard(view)) == "-Name");
        var card = Assert.IsType<CommandSignatureCard>(FindCard(view));
        Assert.Equal("Get-Process", card.FindControl<TextBlock>("SignatureCommandName")!.Text);

        Press(shell, Key.Back, PhysicalKey.Backspace);
        Assert.Equal(edited, editor.Text);
        Assert.Same(card, FindCard(view));
        Assert.True(card.FindControl<TextBlock>("SignatureRefreshStatus")!.IsVisible);
        await UiTestHost.WaitForAsync(() => ActiveParameter(card) == "-Name");
        Assert.Same(card, FindCard(view));

        Press(shell, Key.End, PhysicalKey.End);
        Assert.Equal(edited.IndexOf('\n'), editor.CaretOffset);
        Assert.Same(card, FindCard(view));
        await UiTestHost.WaitForAsync(() => ActiveParameter(card) == "-Module");
        Assert.Same(card, FindCard(view));
        Assert.True(view.IsEditorFocused);
        Assert.False(view.IsCompletionWindowOpen);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "live-editor-signature-module.png", shell.ContentRoot)));

        Press(shell, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(edited.Length, editor.CaretOffset);
        await UiTestHost.WaitForAsync(() => FindCard(view) is null);

        RequestSignature(shell);
        await UiTestHost.WaitForAsync(() => ActiveParameter(FindCard(view)) == "-Name");
        Press(shell, Key.Escape, PhysicalKey.Escape);
        Assert.Null(FindCard(view));

        RequestSignature(shell);
        await UiTestHost.WaitForAsync(() => ActiveParameter(FindCard(view)) == "-Name");
        Press(shell, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Contains("-Name", view.VisibleCompletionItems);
        Assert.Null(FindCard(view));
        Assert.Equal(edited, editor.Text);
        Assert.Equal(edited, document.Text);
        Assert.Equal(edited.Length, editor.CaretOffset);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task SignatureFollowsTheSameAnchorAfterAnEarlierEditButDoesNotRefreshDiscoverySource()
    {
        var sessions = new ControlledSignatureSessions();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IPowerShellSessionManager>(sessions));
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        const string source = FixturePrefix + FixtureCommand + " -First one";
        editor.Text = source;
        editor.CaretOffset = source.Length;
        Assert.True(view.FocusEditor());
        RequestSignature(shell);
        var initial = await sessions.NextAsync();
        initial.Reply.SetResult(Help("First", 0, "ByName"));
        await UiTestHost.WaitForAsync(() => ActiveParameter(FindCard(view)) == "-First");
        var card = FindCard(view);

        const string inserted = "# earlier edit\n";
        editor.Document.Insert(0, inserted);
        var moved = await sessions.NextAsync();
        Assert.Equal(inserted + source, moved.Text);
        Assert.Equal(moved.Text.Length, moved.Caret);
        moved.Reply.SetResult(Help("First", 0, "ByName") with { InvocationStartOffset = inserted.Length + FixturePrefix.Length });
        await UiTestHost.WaitForAsync(() => ActiveParameter(card) == "-First");
        Assert.Same(card, FindCard(view));

        editor.Document.Insert(0, "#requires -Modules PsaUnloadedSignatureFixture\n");
        await UiTestHost.WaitForAsync(() => FindCard(view) is null);
        Assert.False(sessions.HasPendingRequest);
    }

    [AvaloniaFact]
    public async Task RefreshRejectsAnOlderReplyAtTheSameCaretAndKeepsOnlyACompatibleManualPage()
    {
        var sessions = new ControlledSignatureSessions();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IPowerShellSessionManager>(sessions));
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        const string firstArgument = FixturePrefix + FixtureCommand + " -First one";
        const string suffix = " -Second two";
        const string edited = FixturePrefix + FixtureCommand + " -First on" + suffix;
        editor.Text = firstArgument + suffix;
        editor.CaretOffset = firstArgument.Length;
        Assert.True(view.FocusEditor());

        RequestSignature(shell);
        var initial = await sessions.NextAsync();
        Assert.Equal((firstArgument + suffix, firstArgument.Length), (initial.Text, initial.Caret));
        initial.Reply.SetResult(Help("First", 0, "ByName", "Detailed"));
        await UiTestHost.WaitForAsync(() => ActiveParameter(FindCard(view)) == "-First");
        var card = Assert.IsType<CommandSignatureCard>(FindCard(view));
        Assert.Equal("ByName (default)", SetLabel(card));

        Press(shell, Key.Back, PhysicalKey.Backspace);
        var automatic = await sessions.NextAsync();
        Assert.Equal((edited, firstArgument.Length - 1), (automatic.Text, automatic.Caret));
        automatic.Reply.SetResult(Help("First", 0, "Detailed", "ByName"));
        await UiTestHost.WaitForAsync(() => SetLabel(card) == "Detailed" && ActiveParameter(card) == "-First");

        Press(shell, Key.PageDown, PhysicalKey.PageDown);
        Assert.Equal("ByName (default)", SetLabel(card));
        Assert.Equal(firstArgument.Length - 1, editor.CaretOffset);

        Press(shell, Key.End, PhysicalKey.End);
        var stale = await sessions.NextAsync();
        Assert.Equal((edited, edited.Length), (stale.Text, stale.Caret));
        Assert.False(stale.Token.IsCancellationRequested);
        Press(shell, Key.Left, PhysicalKey.ArrowLeft);
        Press(shell, Key.Right, PhysicalKey.ArrowRight);
        var latest = await sessions.NextAsync();
        Assert.Equal((stale.Text, stale.Caret), (latest.Text, latest.Caret));
        Assert.True(stale.Token.IsCancellationRequested);
        Assert.Same(card, FindCard(view));

        latest.Reply.SetResult(Help("Second", 1, "ByName", "Detailed"));
        await UiTestHost.WaitForAsync(() => ActiveParameter(card) == "-Second");
        Assert.Equal("ByName (default)", SetLabel(card));
        stale.Reply.SetResult(Help("First", 0, "Detailed", "ByName"));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Same(card, FindCard(view));
        Assert.Equal("-Second", ActiveParameter(card));
        Assert.Equal("ByName (default)", SetLabel(card));

        Press(shell, Key.Back, PhysicalKey.Backspace);
        var incompatible = await sessions.NextAsync();
        Assert.Equal((edited[..^1], edited.Length - 1), (incompatible.Text, incompatible.Caret));
        incompatible.Reply.SetResult(Help("Second", 0, "Detailed"));
        await UiTestHost.WaitForAsync(() => SetLabel(card) == "Detailed" && ActiveParameter(card) == "-Second");
        Assert.Same(card, FindCard(view));
    }

    private const string FixturePrefix = "# live signature\n";
    private const string FixtureCommand = "Get-PsaSignature";

    private static CommandSignatureCard? FindCard(DocumentEditorView view) =>
        view.GetVisualDescendants().OfType<CommandSignatureCard>().SingleOrDefault();

    private static string? ActiveParameter(CommandSignatureCard? card) =>
        card?.FindControl<TextBlock>("SignatureActiveParameter") is { IsEffectivelyVisible: true, Bounds.Height: > 0 } text
            ? text.Text : null;

    private static string? SetLabel(CommandSignatureCard card) => card.FindControl<TextBlock>("SignatureSetLabel")!.Text;

    private static void RequestSignature(UiShellHandle shell) =>
        Press(shell, Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);

    private static void Press(UiShellHandle shell, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None) =>
        shell.Window.KeyPress(key, modifiers, physicalKey, null);

    private static CommandSignatureHelp Help(string active, int selectedIndex, params string[] sets) =>
        new(FixtureCommand, FixtureCommand, "Fixture", sets.Select(name => new CommandSignatureSet(name,
            $"{FixtureCommand} [-First <String>] [-Second <String>]", name == "ByName", active,
            [new("First", "String", false, null, false), new("Second", "String", false, null, false)]))
            .ToArray(), selectedIndex) { InvocationStartOffset = FixturePrefix.Length };

    public sealed record PendingSignature(string Text, int Caret, CancellationToken Token)
    {
        // Intentionally allow replies after cancellation to exercise the editor's generation check.
        public TaskCompletionSource<CommandSignatureHelp?> Reply { get; } = new();
    }

    private sealed class ControlledSignatureSessions : IPowerShellSessionManager
    {
        private readonly ConcurrentQueue<PendingSignature> _requests = new();
        public bool HasPendingRequest => !_requests.IsEmpty;

        public async Task<PendingSignature> NextAsync()
        {
            await UiTestHost.WaitForAsync(() => !_requests.IsEmpty);
            Assert.True(_requests.TryDequeue(out var request));
            return request;
        }

        public Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken)
        {
            var session = DispatchProxy.Create<IPowerShellSession, SignatureSession>();
            ((SignatureSession)(object)session).Requests = _requests;
            return Task.FromResult(session);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public class SignatureSession : DispatchProxy
    {
        public ConcurrentQueue<PendingSignature> Requests { private get; set; } = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name switch
        {
            "get_Name" => "live-editor-signature-fixture",
            "get_ActiveLocalRunspaceId" => null,
            nameof(IPowerShellSession.GetBreakpointSnapshot) => Array.Empty<BreakpointInfo>(),
            nameof(IPowerShellSession.GetDrivesAsync) => Task.FromResult<IReadOnlyList<ProviderEntry>>([]),
            nameof(IPowerShellSession.GetPromptTextAsync) => Task.FromResult("PS> "),
            nameof(IPowerShellSession.ParseAsync) => Task.FromResult<IReadOnlyList<ParseIssue>>([]),
            nameof(IPowerShellSession.DisposeAsync) => ValueTask.CompletedTask,
            nameof(IPowerShellSession.GetEditorCommandSignatureHelpAsync) when arguments is [string text, int caret, CancellationToken token] =>
                Queue(text, caret, token),
            nameof(IPowerShellSession.GetEditorCommandSignatureHelpAsync) when arguments is [WorkspaceSignatureHelpRequest request, CancellationToken token] =>
                Queue(request.Caller.Text, request.CaretOffset, token),
            nameof(IPowerShellSession.GetEditorMethodOpeningSignatureHelpAsync) when arguments is [string text, int caret, CancellationToken token] =>
                Queue(text, caret, token),
            _ => throw new NotSupportedException(method?.Name)
        };

        private Task<CommandSignatureHelp?> Queue(string text, int caret, CancellationToken token)
        {
            var pending = new PendingSignature(text, caret, token);
            Requests.Enqueue(pending);
            return pending.Reply.Task;
        }
    }
}
