using System.Collections.Concurrent;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class DotSourcedDefinitionUiTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static int UseOffset => DotSourcedDefinitionFiles.MainText.IndexOf(DotSourcedDefinitionFiles.Command, StringComparison.Ordinal);

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShortcutAndPointerMenuJumpToTheAlreadyOpenDirtySibling(bool fromMenu)
    {
        using var files = new DotSourcedDefinitionFiles();
        var workspaceFiles = new TrackingWorkspaceFiles();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(workspaceFiles));
        shell.Window.Width = 1080;
        shell.Window.Height = 760;
        var (caller, target) = await OpenPairAsync(shell, files);
        target.Text = files.DirtyHelper;
        var readsBefore = workspaceFiles.Reads;
        var runspace = shell.ViewModel.SelectedRunspace!;
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        var (view, editor) = await FocusCallerAsync(shell, caller, fromMenu ? 0 : UseOffset + 2);

        if (fromMenu)
        {
            var textView = editor.TextArea.TextView;
            textView.EnsureVisualLines();
            var location = editor.Document.GetLocation(UseOffset + 3);
            var point = textView.GetVisualPosition(new TextViewPosition(location), VisualYPosition.TextMiddle) -
                textView.ScrollOffset + new Vector(2, 0);
            Click(shell.Window, textView.TranslatePoint(point, shell.Window)!.Value, MouseButton.Right);
            await UiTestHost.WaitForAsync(() => textView.ContextMenu is { IsOpen: true } menu &&
                menu.Items.OfType<MenuItem>().Any(item => item.Header as string == "Go to Dot-Sourced Definition" && item.Bounds.Width > 0));
            var definition = Assert.Single(textView.ContextMenu!.Items.OfType<MenuItem>(),
                item => item.Header as string == "Go to Dot-Sourced Definition");
            Assert.Contains(textView.ContextMenu.Items.OfType<MenuItem>(), item => item.Header as string == "Break on Command");
            var popup = TopLevel.GetTopLevel(definition)!;
            Click(popup, definition.TranslatePoint(new Point(definition.Bounds.Width / 2, definition.Bounds.Height / 2), popup)!.Value,
                MouseButton.Left);
        }
        else
        {
            Press(shell.Window, RawInputModifiers.Alt);
        }

        var nameOffset = target.Text.IndexOf(DotSourcedDefinitionFiles.Command, StringComparison.Ordinal);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(shell.ViewModel.SelectedDocument, target) &&
            UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor") is { } current &&
            current.Text == target.Text && current.CaretOffset == nameOffset && current.TextArea.IsFocused);
        Assert.Equal(nameOffset, target.CaretOffset);
        Assert.True(target.IsDirty);
        Assert.Equal(files.DirtyHelper, target.Text);
        Assert.Equal(DotSourcedDefinitionFiles.MainText, caller.Text);
        Assert.Equal(readsBefore, workspaceFiles.Reads);
        // The startup prompt may arrive independently of editor navigation.
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count > 0);
        Assert.Empty(runspace.Session.GetBreakpointSnapshot());
        Assert.False(File.Exists(files.ExecutedMarker));
        if (!fromMenu)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "dot-sourced-definition.png", shell.ContentRoot)));
        }
    }

    [AvaloniaFact]
    public async Task LateRepliesCannotNavigateAfterRevisionPathOrOwnerChanges()
    {
        using var files = new DotSourcedDefinitionFiles();
        var manager = new DelayedDefinitionSessions();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IPowerShellSessionManager>(manager));
        var owner = shell.ViewModel;
        var (caller, target) = await OpenPairAsync(shell, files);
        target.Text = files.DirtyHelper;
        var runspace = owner.SelectedRunspace!;
        await owner.NewRunspaceCommand.ExecuteAsync(null);
        var otherRunspace = owner.SelectedRunspace!;
        owner.SelectedRunspace = runspace;
        await FocusCallerAsync(shell, caller, UseOffset + 2);

        // Plain F12 still belongs to DevTools, not this editor action.
        Press(shell.Window, RawInputModifiers.None);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Empty(manager.Requests);

        foreach (var invalidate in new Action[]
        {
            () => { target.Text += "\n# temporary"; target.Text = files.DirtyHelper; },
            () => { target.SourcePath = files.Main; target.SourcePath = files.Helper; },
            () => { caller.SourcePath = files.Helper; caller.SourcePath = files.Main; },
            () => { caller.Text += "\n# temporary"; caller.Text = DotSourcedDefinitionFiles.MainText; },
            () => { owner.Documents.Remove(target); owner.Documents.Add(target); },
            () => { owner.SelectedDocument = target; owner.SelectedDocument = caller; },
            () => { owner.SelectedRunspace = otherRunspace; owner.SelectedRunspace = runspace; },
            () => { owner.WorkspaceFolderPath = files.Root; owner.WorkspaceFolderPath = files.Workspace; },
            () => { runspace.IsBusy = true; runspace.IsBusy = false; }
        })
        {
            var request = await RequestAsync();
            invalidate();
            Assert.True(request.Token.IsCancellationRequested);
            await RejectReplyAsync(request);
        }

        var workspaceRequest = await RequestAsync();
        await owner.OpenFolderAsync(files.Workspace, Token);
        await RejectReplyAsync(workspaceRequest);

        async Task<PendingDefinition> RequestAsync()
        {
            await FocusCallerAsync(shell, caller, UseOffset + 2);
            Press(shell.Window, RawInputModifiers.Alt);
            await UiTestHost.WaitForAsync(() => !manager.Requests.IsEmpty);
            Assert.True(manager.Requests.TryDequeue(out var pending));
            Assert.Equal(files.Main, pending.Request.Caller.SourcePath);
            Assert.Equal(UseOffset + 2, pending.Request.CaretOffset);
            Assert.Equal(target.TextRevision, Assert.Single(pending.Request.OpenScripts).Revision);
            Assert.False(pending.Token.IsCancellationRequested);
            return pending;
        }

        async Task RejectReplyAsync(PendingDefinition request)
        {
            var snapshot = Assert.Single(request.Request.OpenScripts);
            var offset = snapshot.Text.IndexOf(DotSourcedDefinitionFiles.Command, StringComparison.Ordinal);
            request.Reply.SetResult(new(snapshot, DotSourcedDefinitionFiles.Command, offset));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Same(caller, owner.SelectedDocument);
            Assert.NotEqual(offset, target.CaretOffset);
        }
    }

    private static async Task<(DocumentTabViewModel Caller, DocumentTabViewModel Target)> OpenPairAsync(
        UiShellHandle shell, DotSourcedDefinitionFiles files)
    {
        var owner = shell.ViewModel;
        await owner.OpenFolderAsync(files.Workspace, Token);
        await owner.OpenDocumentFromPathAsync(files.Helper, Token);
        var target = owner.SelectedDocument!;
        await owner.OpenDocumentFromPathAsync(files.Main, Token);
        return (owner.SelectedDocument!, target);
    }

    private static async Task<(DocumentEditorView View, TextEditor Editor)> FocusCallerAsync(
        UiShellHandle shell, DocumentTabViewModel caller, int offset)
    {
        shell.ViewModel.SelectedDocument = caller;
        caller.CaretOffset = offset;
        await UiTestHost.WaitForAsync(() => UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window).DataContext == caller);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        Assert.True(view.FocusEditor());
        return (view, editor);
    }

    private static void Press(TopLevel topLevel, RawInputModifiers modifiers)
    {
        topLevel.KeyPress(Key.F12, modifiers, PhysicalKey.F12, null);
        topLevel.KeyRelease(Key.F12, modifiers, PhysicalKey.F12, null);
    }

    private static void Click(TopLevel topLevel, Point point, MouseButton button)
    {
        topLevel.MouseMove(point);
        topLevel.MouseDown(point, button);
        topLevel.MouseUp(point, button);
    }

    private sealed class TrackingWorkspaceFiles : IWorkspaceFileService
    {
        private readonly WorkspaceFileService _files = new();
        private int _reads;
        public int Reads => Volatile.Read(ref _reads);

        public Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string path, CancellationToken token) =>
            _files.GetEntriesAsync(path, token);
        public Task<string> ReadAllTextAsync(string path, CancellationToken token)
        {
            Interlocked.Increment(ref _reads);
            return _files.ReadAllTextAsync(path, token);
        }
        public Task WriteAllTextAsync(string path, string content, CancellationToken token) =>
            _files.WriteAllTextAsync(path, content, token);
        public Task<WorkspaceFileWriteResult> WriteExistingTextIfUnchangedAsync(string path, string expectedText, string content, CancellationToken token) =>
            _files.WriteExistingTextIfUnchangedAsync(path, expectedText, content, token);
        public Task CreateNewTextAsync(string path, string content, CancellationToken token) =>
            _files.CreateNewTextAsync(path, content, token);
    }

    public sealed record PendingDefinition(DotSourcedDefinitionRequest Request, CancellationToken Token)
    {
        // Ignore cancellation on purpose: the view must also reject late success.
        public TaskCompletionSource<DotSourcedDefinitionLocation?> Reply { get; } = new();
    }

    private sealed class DelayedDefinitionSessions : IPowerShellSessionManager
    {
        public ConcurrentQueue<PendingDefinition> Requests { get; } = new();

        public Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken)
        {
            var session = DispatchProxy.Create<IPowerShellSession, DelayedDefinitionSession>();
            ((DelayedDefinitionSession)(object)session).Requests = Requests;
            return Task.FromResult(session);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public class DelayedDefinitionSession : DispatchProxy
    {
        public ConcurrentQueue<PendingDefinition> Requests { get; set; } = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name switch
        {
            "get_Name" => "definition-fixture",
            "get_ActiveLocalRunspaceId" => null,
            nameof(IPowerShellSession.GetBreakpointSnapshot) => Array.Empty<BreakpointInfo>(),
            nameof(IPowerShellSession.GetDrivesAsync) => Task.FromResult<IReadOnlyList<ProviderEntry>>([]),
            nameof(IPowerShellSession.GetPromptTextAsync) => Task.FromResult("PS> "),
            nameof(IPowerShellSession.DisposeAsync) => ValueTask.CompletedTask,
            nameof(IPowerShellSession.GetDotSourcedDefinitionAsync) => Queue(arguments!),
            _ => throw new NotSupportedException(method?.Name)
        };

        private Task<DotSourcedDefinitionLocation?> Queue(object?[] arguments)
        {
            var request = new PendingDefinition((DotSourcedDefinitionRequest)arguments[0]!, (CancellationToken)arguments[1]!);
            Requests.Enqueue(request);
            return request.Reply.Task;
        }
    }
}
