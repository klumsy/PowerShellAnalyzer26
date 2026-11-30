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
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class DotSourcedCompletionUiTests
{
    private const string Import = ". \"$PSScriptRoot/Helpers.ps1\"\n";
    private const string Query = Import + "Get-WorkspaceW";
    private const string Suffix = " # keep the caller suffix";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task UnopenedSiblingCompletesInTheEditorAndDoesNotCreateATab()
    {
        using var files = new DotSourcedDefinitionFiles();
        await File.WriteAllTextAsync(files.Helper, DiskSiblingCompletionTests.Declaration, Token);
        var reads = new CountingWorkspaceFiles();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(reads));
        shell.Window.Width = 1080;
        shell.Window.Height = 760;
        var owner = shell.ViewModel;
        await owner.OpenFolderAsync(files.Workspace, Token);
        await owner.OpenDocumentFromPathAsync(files.Main, Token);
        var caller = owner.SelectedDocument!;
        var readsBefore = reads.ReadCount;
        var runspace = owner.SelectedRunspace!;
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        var transcriptCount = runspace.TranscriptBlocks.Count;

        const string command = Import + DiskSiblingCompletionTests.DiskName;
        const string partial = Import + "Get-WorkspaceD";
        var (view, editor) = await SetCallerAsync(shell, caller, partial + "Typo" + Suffix, partial.Length);
        ExplicitCompletion(shell.Window);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal([DiskSiblingCompletionTests.DiskName], view.VisibleCompletionItems);
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(command + Suffix, caller.Text);
        Assert.Equal(command.Length, editor.CaretOffset);

        const string parameter = command + " -";
        await SetCallerAsync(shell, caller, parameter + Suffix, parameter.Length);
        shell.Window.KeyTextInput("D");
        await UiTestHost.WaitForAsync(() => shell.Window.GetVisualDescendants()
            .OfType<CompletionCandidateRow>().Any(row => row.Bounds.Width > 0));
        Assert.Equal(["-Destination", "-Detail"], view.VisibleCompletionItems);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "dot-sourced-disk-sibling-completion.png", shell.ContentRoot)));
        Press(shell.Window, Key.Down, PhysicalKey.ArrowDown);
        Press(shell.Window, Key.Enter, PhysicalKey.Enter);

        Assert.Equal(parameter + "Detail" + Suffix, caller.Text);
        Assert.Equal((parameter + "Detail").Length, editor.CaretOffset);
        Assert.DoesNotContain(owner.Documents, document => document.SourcePath == files.Helper);
        Assert.Equal(readsBefore, reads.ReadCount);
        Assert.Equal(transcriptCount, runspace.TranscriptBlocks.Count);
        Assert.False(File.Exists(files.ExecutedMarker));
    }

    [AvaloniaFact]
    public async Task OpeningAnUnopenedSiblingAndClosingAnOpenOneRejectPendingReplies()
    {
        using var files = new DotSourcedDefinitionFiles();
        var manager = new DelayedCompletionSessions();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IPowerShellSessionManager>(manager));
        var owner = shell.ViewModel;
        await owner.OpenFolderAsync(files.Workspace, Token);
        await owner.OpenDocumentFromPathAsync(files.Main, Token);
        var caller = owner.SelectedDocument!;
        var (closedView, disk) = await StartAsync();
        Assert.Empty(disk.Request.OpenScripts);

        await owner.OpenDocumentFromPathAsync(files.Helper, Token);
        var sibling = owner.SelectedDocument!;
        sibling.Text = files.DirtyHelper;
        await SetCallerAsync(shell, caller, Query, Query.Length);
        await RejectAsync(closedView, disk);

        var (openView, buffer) = await StartAsync();
        Assert.Equal(files.DirtyHelper, Assert.Single(buffer.Request.OpenScripts).Text);
        owner.Documents.Remove(sibling);
        await RejectAsync(openView, buffer);

        var (_, latest) = await StartAsync();
        Assert.Empty(latest.Request.OpenScripts);
        latest.Reply.SetResult([]);

        async Task<(DocumentEditorView, PendingCompletion)> StartAsync()
        {
            var (view, _) = await SetCallerAsync(shell, caller, Query, Query.Length);
            ExplicitCompletion(shell.Window);
            await UiTestHost.WaitForAsync(() => !manager.Requests.IsEmpty);
            Assert.True(manager.Requests.TryDequeue(out var pending));
            Assert.False(pending.Token.IsCancellationRequested);
            return (view, pending);
        }

        async Task RejectAsync(DocumentEditorView view, PendingCompletion pending)
        {
            Assert.True(pending.Token.IsCancellationRequested);
            pending.Reply.SetResult([Candidate()]);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.False(view.IsCompletionWindowOpen);
            Assert.Equal(Query, caller.Text);
        }
    }

    [AvaloniaFact]
    public async Task InsertsNamesAndParametersFromDirtySiblingWithoutOpeningOrRunningScripts()
    {
        using var files = new DotSourcedDefinitionFiles();
        var reads = new CountingWorkspaceFiles();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(reads));
        shell.Window.Width = 1080;
        shell.Window.Height = 760;
        var owner = shell.ViewModel;
        var (caller, sibling) = await OpenPairAsync(shell, files);
        sibling.Text = files.DirtyHelper.Replace("param($Name)", "param([string]$Name, [string]$Note)", StringComparison.Ordinal);
        var readCount = reads.ReadCount;
        var runspace = owner.SelectedRunspace!;
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        var transcriptCount = runspace.TranscriptBlocks.Count;

        var (view, editor) = await SetCallerAsync(shell, caller, Query + "Typo -Name demo" + Suffix, Query.Length);
        ExplicitCompletion(shell.Window);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(["Get-WorkspaceWidget"], view.VisibleCompletionItems);
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(Import + "Get-WorkspaceWidget -Name demo" + Suffix, caller.Text);
        Assert.Equal((Import + "Get-WorkspaceWidget").Length, editor.CaretOffset);

        const string prefix = Import + "Get-WorkspaceWidget -";
        await SetCallerAsync(shell, caller, prefix + Suffix, prefix.Length);
        shell.Window.KeyTextInput("N");
        await UiTestHost.WaitForAsync(() => shell.Window.GetVisualDescendants()
            .OfType<CompletionCandidateRow>().Any(row => row.Bounds.Width > 0));
        Assert.Equal(["-Name", "-Note"], view.VisibleCompletionItems);
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(shell.Window);
        Assert.Contains("Helpers.ps1", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "dot-sourced-completion.png", shell.ContentRoot)));

        Press(shell.Window, Key.Down, PhysicalKey.ArrowDown);
        Press(shell.Window, Key.Enter, PhysicalKey.Enter);
        Assert.Equal(prefix + "Note" + Suffix, caller.Text);
        Assert.Equal((prefix + "Note").Length, editor.CaretOffset);
        Assert.False(view.IsCompletionWindowOpen);
        Assert.Same(caller, owner.SelectedDocument);
        Assert.True(sibling.IsDirty);
        Assert.Contains("[string]$Note", sibling.Text);
        Assert.Equal(readCount, reads.ReadCount);
        Assert.Equal(transcriptCount, runspace.TranscriptBlocks.Count);
        Assert.False(File.Exists(files.ExecutedMarker));
    }

    [AvaloniaFact]
    public async Task ConditionalImportsAndClosedSiblingsLeaveOnlyTheNativePopupRows()
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (caller, sibling) = await OpenPairAsync(shell, files);
        sibling.Text = files.DirtyHelper;
        var owner = shell.ViewModel;
        var runspace = owner.SelectedRunspace!;
        var events = await runspace.Session.ExecuteAsync(new ExecutionRequest("function Get-WorkspaceWitness {}"), Token);
        await foreach (var item in events.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
        }

        await AssertNativePopupAsync("if ($true) {\n" + Import + "}\nGet-WorkspaceW");
        owner.Documents.Remove(sibling);
        await AssertNativePopupAsync(Query);
        Assert.False(File.Exists(files.ExecutedMarker));

        async Task AssertNativePopupAsync(string text)
        {
            var (view, _) = await SetCallerAsync(shell, caller, text, text.Length);
            ExplicitCompletion(shell.Window);
            await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
            var visible = view.VisibleCompletionItems;
            Press(shell.Window, Key.Escape, PhysicalKey.Escape);
            Assert.Equal(["Get-WorkspaceWitness"], visible);
            Assert.False(view.IsCompletionWindowOpen);
            Assert.Equal(text, caller.Text);
        }
    }

    [AvaloniaFact]
    public async Task LateRepliesAndVisibleRowsAreInvalidatedBySnapshotAndOwnerChanges()
    {
        using var files = new DotSourcedDefinitionFiles();
        var manager = new DelayedCompletionSessions();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IPowerShellSessionManager>(manager));
        var owner = shell.ViewModel;
        var (caller, sibling) = await OpenPairAsync(shell, files);
        sibling.Text = files.DirtyHelper;
        var runspace = owner.SelectedRunspace!;
        await owner.NewRunspaceCommand.ExecuteAsync(null);
        var other = owner.SelectedRunspace!;
        owner.SelectedRunspace = runspace;

        foreach (var invalidate in new Action[]
        {
            () => { sibling.Text += "\n# temporary"; sibling.Text = files.DirtyHelper; },
            () => { sibling.SourcePath = files.Main; sibling.SourcePath = files.Helper; },
            () => { caller.SourcePath = files.Helper; caller.SourcePath = files.Main; },
            () => { caller.Text += "\n# temporary"; caller.Text = Query; },
            () => { owner.Documents.Remove(sibling); owner.Documents.Add(sibling); },
            () => { owner.SelectedDocument = sibling; owner.SelectedDocument = caller; },
            () => { owner.WorkspaceFolderPath = files.Root; owner.WorkspaceFolderPath = files.Workspace; },
            () => { owner.SelectedRunspace = other; owner.SelectedRunspace = runspace; }
        })
        {
            var (view, pending) = await StartAsync();
            invalidate();
            Assert.True(pending.Token.IsCancellationRequested);
            await RejectAsync(view, pending);
        }

        var (reopenedView, reopen) = await StartAsync();
        await owner.OpenFolderAsync(files.Workspace, Token);
        await RejectAsync(reopenedView, reopen);

        var (visibleView, visible) = await StartAsync();
        visible.Reply.SetResult([Candidate()]);
        await UiTestHost.WaitForAsync(() => visibleView.IsCompletionWindowOpen);
        sibling.Text = "function Get-WorkspaceDifferent {}";
        Assert.False(visibleView.IsCompletionWindowOpen);
        Assert.Equal(Query, caller.Text);

        async Task<(DocumentEditorView View, PendingCompletion Pending)> StartAsync()
        {
            var (view, _) = await SetCallerAsync(shell, caller, Query, Query.Length);
            ExplicitCompletion(shell.Window);
            await UiTestHost.WaitForAsync(() => !manager.Requests.IsEmpty);
            Assert.True(manager.Requests.TryDequeue(out var pending));
            Assert.False(pending.Token.IsCancellationRequested);
            Assert.Equal(files.Workspace, pending.Request.WorkspaceRoot);
            Assert.Equal(caller.TextRevision, pending.Request.Caller.Revision);
            Assert.Equal(sibling.TextRevision, Assert.Single(pending.Request.OpenScripts).Revision);
            return (view, pending);
        }

        async Task RejectAsync(DocumentEditorView view, PendingCompletion pending)
        {
            pending.Reply.SetResult([Candidate()]);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.False(view.IsCompletionWindowOpen);
            Assert.Equal(Query, caller.Text);
        }
    }

    private static CompletionItem Candidate() => new("Get-WorkspaceWidget", "Get-WorkspaceWidget", "Helpers.ps1",
        Import.Length, Query.Length - Import.Length, CompletionKind.Command);

    private static async Task<(DocumentTabViewModel Caller, DocumentTabViewModel Sibling)> OpenPairAsync(
        UiShellHandle shell, DotSourcedDefinitionFiles files)
    {
        var owner = shell.ViewModel;
        await owner.OpenFolderAsync(files.Workspace, Token);
        await owner.OpenDocumentFromPathAsync(files.Helper, Token);
        var sibling = owner.SelectedDocument!;
        await owner.OpenDocumentFromPathAsync(files.Main, Token);
        return (owner.SelectedDocument!, sibling);
    }

    private static async Task<(DocumentEditorView View, TextEditor Editor)> SetCallerAsync(
        UiShellHandle shell, DocumentTabViewModel caller, string text, int caret)
    {
        shell.ViewModel.SelectedDocument = caller;
        caller.Text = text;
        caller.CaretOffset = caret;
        await UiTestHost.WaitForAsync(() =>
            UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window).DataContext == caller);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        Assert.True(view.FocusEditor());
        return (view, UiTestHost.FindRequiredDescendant<TextEditor>(view));
    }

    private static void ExplicitCompletion(Window window) => Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);

    private static void Press(Window window, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physicalKey, null);
        window.KeyRelease(key, modifiers, physicalKey, null);
    }

    private sealed class CountingWorkspaceFiles : IWorkspaceFileService
    {
        private readonly WorkspaceFileService _inner = new();
        private int _reads;
        public int ReadCount => Volatile.Read(ref _reads);

        public Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string path, CancellationToken token) =>
            _inner.GetEntriesAsync(path, token);
        public Task<string> ReadAllTextAsync(string path, CancellationToken token)
        {
            Interlocked.Increment(ref _reads);
            return _inner.ReadAllTextAsync(path, token);
        }
        public Task WriteAllTextAsync(string path, string text, CancellationToken token) => _inner.WriteAllTextAsync(path, text, token);
        public Task<WorkspaceFileWriteResult> WriteExistingTextIfUnchangedAsync(string path, string expectedText, string text, CancellationToken token) =>
            _inner.WriteExistingTextIfUnchangedAsync(path, expectedText, text, token);
        public Task CreateNewTextAsync(string path, string text, CancellationToken token) => _inner.CreateNewTextAsync(path, text, token);
    }

    public sealed record PendingCompletion(WorkspaceCompletionRequest Request, CancellationToken Token)
    {
        public TaskCompletionSource<IReadOnlyList<CompletionItem>> Reply { get; } = new();
    }

    private sealed class DelayedCompletionSessions : IPowerShellSessionManager
    {
        public ConcurrentQueue<PendingCompletion> Requests { get; } = new();

        public Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken)
        {
            var session = DispatchProxy.Create<IPowerShellSession, DelayedCompletionSession>();
            ((DelayedCompletionSession)(object)session).Requests = Requests;
            return Task.FromResult(session);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public class DelayedCompletionSession : DispatchProxy
    {
        public ConcurrentQueue<PendingCompletion> Requests { get; set; } = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name switch
        {
            "get_Name" => "dot-source-completion-fixture",
            "get_ActiveLocalRunspaceId" => null,
            nameof(IPowerShellSession.GetBreakpointSnapshot) => Array.Empty<BreakpointInfo>(),
            nameof(IPowerShellSession.GetDrivesAsync) => Task.FromResult<IReadOnlyList<ProviderEntry>>([]),
            nameof(IPowerShellSession.GetPromptTextAsync) => Task.FromResult("PS> "),
            nameof(IPowerShellSession.DisposeAsync) => ValueTask.CompletedTask,
            nameof(IPowerShellSession.CompleteEditorAsync) when arguments is [WorkspaceCompletionRequest request, CancellationToken token] =>
                Queue(request, token),
            _ => throw new NotSupportedException(method?.Name)
        };

        private Task<IReadOnlyList<CompletionItem>> Queue(WorkspaceCompletionRequest request, CancellationToken token)
        {
            var pending = new PendingCompletion(request, token);
            Requests.Enqueue(pending);
            return pending.Reply.Task;
        }
    }
}
