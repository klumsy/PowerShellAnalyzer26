using System.Collections.Concurrent;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorCommandHoverUiTests
{
    private const string Draft = "# Region inventory\nGet-RegionInventory -Region 'North Gate'\n# End of report";
    private const string Synopsis = "Lists the current inventory for the requested region.";
    private const string Command = "Get-RegionInventory";
    private static readonly TimeSpan HoverInterval = TimeSpan.FromMilliseconds(750);

    [AvaloniaFact]
    public async Task PointerShowsLocalSynopsisButF1StillUsesTheFullHelpSurface()
    {
        var token = TestContext.Current.CancellationToken;
        var enrichment = new NoOnlineHelp();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(
            configureServices: services => services.AddSingleton<IOnlineHelpEnrichmentService>(enrichment));
        shell.Window.Width = 1030;
        shell.Window.Height = 720;
        var runspace = shell.ViewModel.SelectedRunspace!;
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        var definition = $$"""
            function {{Command}} {
                <#
                .SYNOPSIS
                {{Synopsis}}
                #>
                param($Region)
                throw 'The editor must not run this command'
            }
            """;
        var events = await runspace.Session.ExecuteAsync(new ExecutionRequest(definition), token);
        await foreach (var item in events.ReadAllAsync(token))
        {
            if (item is ExecutionCompletedEvent completed)
            {
                Assert.Empty(completed.Summary.Errors);
            }
        }
        var transcriptCount = runspace.TranscriptBlocks.Count;
        var (view, editor) = SetupEditor(shell);
        var caret = editor.CaretOffset;

        var pointer = await MoveToAsync(shell, editor, Command, 3);
        await UiTestHost.WaitForAsync(() => VisibleTip(shell)?.Text == Synopsis);
        var tip = VisibleTip(shell)!;
        var topLeft = tip.TranslatePoint(default, shell.Window);
        Assert.NotNull(topLeft);
        Assert.InRange(topLeft.Value.X, pointer.X - tip.Bounds.Width, pointer.X + 32);
        Assert.InRange(topLeft.Value.Y, pointer.Y - tip.Bounds.Height - 32, pointer.Y + 48);
        Assert.True(editor.TextArea.IsFocused);
        Assert.Equal(caret, editor.CaretOffset);
        Assert.Equal(Draft, editor.Text);
        Assert.Null(runspace.HelpContent);
        Assert.Equal(0, enrichment.Calls);
        Assert.Equal(transcriptCount, runspace.TranscriptBlocks.Count);

        await Task.Delay(250, token);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-command-synopsis-hover.png", shell.ContentRoot)));

        foreach (var (anchor, relative) in new[] { (" -Region", 2), ("North Gate", 1), ("# End", 2), (Command, Command.Length) })
        {
            await MoveToAsync(shell, editor, anchor, relative);
            Assert.Null(VisibleTip(shell));
            await Task.Delay(HoverInterval, token);
            Assert.Null(VisibleTip(shell));
        }

        Assert.True(view.FocusEditor());
        Press(shell.Window, Key.F1, PhysicalKey.F1);
        await UiTestHost.WaitForAsync(() => runspace.HelpContent?.Synopsis == Synopsis);
        Assert.Equal(Command, runspace.HelpQuery);
        Assert.Equal(RunspaceWorkspaceTab.Help, runspace.SelectedWorkspaceTab);
        Assert.Equal(caret, editor.CaretOffset);
    }

    [AvaloniaFact]
    public async Task RejectsLateRepliesAndSuppressesHoverDuringEditorOverlaysOrDebugging()
    {
        var token = TestContext.Current.CancellationToken;
        var manager = new HoverSessions();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(
            configureServices: services => services.AddSingleton<IPowerShellSessionManager>(manager));
        var owner = shell.ViewModel;
        var document = owner.SelectedDocument!;
        owner.NewDocumentCommand.Execute(null);
        var otherDocument = owner.SelectedDocument!;
        owner.SelectedDocument = document;
        var runspace = owner.SelectedRunspace!;
        await owner.NewRunspaceCommand.ExecuteAsync(null);
        var otherRunspace = owner.SelectedRunspace!;
        owner.SelectedRunspace = runspace;
        var (view, editor) = SetupEditor(shell);

        foreach (var invalidate in new Action[]
        {
            () => shell.Window.MouseMove(new Point(1, 1)),
            () => { editor.Document.Insert(0, "#"); editor.Document.Remove(0, 1); },
            () => { owner.SelectedDocument = otherDocument; owner.SelectedDocument = document; },
            () => { owner.SelectedRunspace = otherRunspace; owner.SelectedRunspace = runspace; },
            () => { runspace.IsBusy = true; runspace.IsBusy = false; },
            () => { runspace.IsDebuggerStopped = true; runspace.IsDebuggerStopped = false; }
        })
        {
            var request = await RequestAsync();
            invalidate();
            Assert.True(request.Token.IsCancellationRequested);
            request.Reply.SetResult("Stale synopsis");
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Null(VisibleTip(shell));
        }

        var shown = await RequestAsync();
        shown.Reply.SetResult(Synopsis);
        await UiTestHost.WaitForAsync(() => VisibleTip(shell)?.Text == Synopsis);
        Assert.True(view.FocusEditor());
        Press(shell.Window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Null(VisibleTip(shell));
        await AssertNoRequestAsync();
        Press(shell.Window, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !view.IsCompletionWindowOpen);

        var pending = await RequestAsync();
        Press(shell.Window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => shell.Window.GetVisualDescendants().OfType<CommandSignatureCard>().Any());
        Assert.True(pending.Token.IsCancellationRequested);
        pending.Reply.SetResult("Overlaid stale synopsis");
        await AssertNoRequestAsync();
        Press(shell.Window, Key.Escape, PhysicalKey.Escape);

        runspace.IsDebuggerStopped = true;
        await AssertNoRequestAsync();
        runspace.IsDebuggerStopped = false;
        runspace.IsBusy = true;
        await AssertNoRequestAsync();
        runspace.IsBusy = false;
        var current = await RequestAsync();
        current.Reply.SetResult(Synopsis);
        await UiTestHost.WaitForAsync(() => VisibleTip(shell)?.Text == Synopsis);

        async Task<HoverRequest> RequestAsync()
        {
            await MoveToAsync(shell, editor, Command, 3);
            await UiTestHost.WaitForAsync(() => !manager.Requests.IsEmpty, timeoutMs: 2500);
            Assert.True(manager.Requests.TryDequeue(out var request));
            Assert.Equal(Draft, request.Text);
            Assert.Equal(Draft.IndexOf(Command, StringComparison.Ordinal) + 3, request.HoverOffset);
            Assert.False(request.Token.IsCancellationRequested);
            return request;
        }

        async Task AssertNoRequestAsync()
        {
            await MoveToAsync(shell, editor, Command, 3);
            await Task.Delay(HoverInterval, token);
            Assert.Empty(manager.Requests);
            Assert.Null(VisibleTip(shell));
        }
    }

    private static (DocumentEditorView View, TextEditor Editor) SetupEditor(UiShellHandle shell)
    {
        var document = shell.ViewModel.SelectedDocument!;
        document.Text = Draft;
        document.CaretOffset = Draft.IndexOf(" -Region", StringComparison.Ordinal) + 3;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        Assert.True(view.FocusEditor());
        return (view, UiTestHost.FindRequiredDescendant<TextEditor>(view));
    }

    private static async Task<Point> MoveToAsync(UiShellHandle shell, TextEditor editor, string anchor, int relative)
    {
        shell.Window.MouseMove(new Point(1, 1));
        var location = editor.Document.GetLocation(editor.Text.IndexOf(anchor, StringComparison.Ordinal) + relative);
        var textView = editor.TextArea.TextView;
        await UiTestHost.WaitForAsync(() =>
        {
            textView.EnsureVisualLines();
            return textView.VisualLines.Any(line => line.FirstDocumentLine.LineNumber == location.Line);
        });
        var position = textView.GetVisualPosition(new TextViewPosition(location), VisualYPosition.TextMiddle) - textView.ScrollOffset;
        var point = textView.TranslatePoint(position + new Vector(2, 0), shell.Window);
        Assert.NotNull(point);
        shell.Window.MouseMove(point.Value);
        return point.Value;
    }

    private static TextBlock? VisibleTip(UiShellHandle shell) => shell.Window.GetVisualDescendants().OfType<TextBlock>()
        .FirstOrDefault(text => text.Name == "EditorCommandSynopsisText" && text.IsEffectivelyVisible && text.Bounds.Width > 0);

    private static void Press(Window window, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physicalKey, null);
        window.KeyRelease(key, modifiers, physicalKey, null);
    }

    private sealed class NoOnlineHelp : IOnlineHelpEnrichmentService
    {
        public int Calls { get; private set; }

        public Task<HelpContent> EnrichAsync(HelpContent localHelp, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(localHelp);
        }
    }

    public sealed record HoverRequest(string Text, int HoverOffset, CancellationToken Token)
    {
        // Deliberately ignore cancellation so late results exercise the view's generation checks.
        public TaskCompletionSource<string?> Reply { get; } = new();
    }

    private sealed class HoverSessions : IPowerShellSessionManager
    {
        public ConcurrentQueue<HoverRequest> Requests { get; } = new();

        public Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken)
        {
            var session = DispatchProxy.Create<IPowerShellSession, HoverSession>();
            ((HoverSession)(object)session).OnHover = request => Requests.Enqueue(request);
            return Task.FromResult(session);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public class HoverSession : DispatchProxy
    {
        internal Action<HoverRequest> OnHover { get; set; } = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name switch
        {
            "get_Name" => "hover-fixture",
            nameof(IPowerShellSession.GetBreakpointSnapshot) => Array.Empty<BreakpointInfo>(),
            nameof(IPowerShellSession.GetDrivesAsync) => Task.FromResult<IReadOnlyList<ProviderEntry>>([]),
            nameof(IPowerShellSession.ParseAsync) => Task.FromResult<IReadOnlyList<ParseIssue>>([]),
            nameof(IPowerShellSession.GetPromptTextAsync) => Task.FromResult("PS> "),
            nameof(IPowerShellSession.DisposeAsync) => ValueTask.CompletedTask,
            nameof(IPowerShellSession.GetEditorCommandSynopsisAsync) => CreateRequest(arguments!),
            nameof(IPowerShellSession.CompleteEditorAsync) => Task.FromResult<IReadOnlyList<CompletionItem>>(
                [new("hover-fixture", "hover-fixture", "Fixture completion", (int)arguments![1]!, 0)]),
            nameof(IPowerShellSession.GetEditorCommandSignatureHelpAsync) => Task.FromResult<CommandSignatureHelp?>(
                new(Command, Command, null, [new("Default", Command + " [-Region <Object>]", true, "Region", [])], 0)),
            _ => throw new NotSupportedException(method?.Name)
        };

        private Task<string?> CreateRequest(object?[] args)
        {
            var request = new HoverRequest((string)args[0]!, (int)args[1]!, (CancellationToken)args[2]!);
            OnHover(request);
            return request.Reply.Task;
        }
    }
}
