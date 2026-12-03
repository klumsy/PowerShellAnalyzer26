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
    public async Task OpensTheClosedWinningHelperAndRevealsTheExactDeclaration(bool fromMenu)
    {
        using var files = new DotSourcedDefinitionFiles();
        var library = Directory.CreateDirectory(Path.Combine(files.Workspace, "lib")).FullName;
        var helper = Path.Combine(library, "Report.ps1");
        const string definition = "# Verified saved helper\r\n\r\nfunction Get-WorkspaceWidget {\r\n    param([string]$Name)\r\n    throw 'Must not execute'\r\n}\r\n";
        const string callerText = ". \"$PSScriptRoot/Helpers.ps1\"\n. \"$PSScriptRoot/lib/Report.ps1\"\nGet-WorkspaceWidget -Name demo";
        File.WriteAllText(files.Main, callerText);
        File.WriteAllText(files.Helper, "function Get-WorkspaceWidget { param($Previous) }");
        File.WriteAllText(helper, definition);
        var workspaceFiles = new TrackingWorkspaceFiles();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(workspaceFiles));
        shell.Window.Width = 1080;
        shell.Window.Height = 760;
        var owner = shell.ViewModel;
        var startup = Assert.Single(owner.Documents);
        await owner.OpenFolderAsync(files.Workspace, Token);
        await owner.OpenDocumentFromPathAsync(files.Main, Token);
        var caller = owner.SelectedDocument!;
        owner.Documents.Remove(startup);
        Assert.Same(caller, Assert.Single(owner.Documents));
        var reads = workspaceFiles.Reads;
        var runspace = owner.SelectedRunspace!;
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);

        var callOffset = callerText.LastIndexOf(DotSourcedDefinitionFiles.Command, StringComparison.Ordinal);
        var (_, editor) = await FocusCallerAsync(shell, caller, fromMenu ? 0 : callOffset + 2);
        await InvokeDefinitionAsync(shell, editor, callOffset, fromMenu);
        var nameOffset = definition.IndexOf(DotSourcedDefinitionFiles.Command, StringComparison.Ordinal);
        await UiTestHost.WaitForAsync(() => owner.SelectedDocument?.SourcePath == helper &&
            UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor") is { } current &&
            current.Text == definition && current.CaretOffset == nameOffset && current.TextArea.IsFocused);

        var target = owner.SelectedDocument!;
        Assert.Equal(nameOffset, target.CaretOffset);
        Assert.Equal(definition, target.Text);
        Assert.False(target.IsDirty);
        Assert.Equal(2, owner.Documents.Count);
        Assert.Equal(reads, workspaceFiles.Reads);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count > 0);
        Assert.False(File.Exists(files.ExecutedMarker));
        if (!fromMenu)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "dot-sourced-closed-definition.png", shell.ContentRoot)));
        }

        var back = shell.Window.FindControl<Button>("NavigateBackToolbarButton");
        var forward = shell.Window.FindControl<Button>("NavigateForwardToolbarButton");
        Assert.NotNull(back);
        Assert.NotNull(forward);
        Assert.True(back.IsEffectivelyEnabled);
        Assert.False(forward.IsEffectivelyEnabled);
        var callerOffset = callOffset + (fromMenu ? 3 : 2);
        shell.Window.KeyPress(Key.OemMinus, RawInputModifiers.Control, PhysicalKey.Minus, null);
        shell.Window.KeyRelease(Key.OemMinus, RawInputModifiers.Control, PhysicalKey.Minus, null);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(owner.SelectedDocument, caller) && CaretAt(callerOffset));
        Assert.True(forward.IsEffectivelyEnabled);
        Assert.False(back.IsEffectivelyEnabled);
        if (!fromMenu)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "source-navigation-return-to-call.png", shell.ContentRoot)));
        }

        Click(shell.Window, forward.TranslatePoint(new Point(forward.Bounds.Width / 2, forward.Bounds.Height / 2),
            shell.Window)!.Value, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(owner.SelectedDocument, target) && CaretAt(nameOffset));
        Assert.False(forward.IsEffectivelyEnabled);
        Assert.Equal(reads, workspaceFiles.Reads);

        bool CaretAt(int expected) => UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor") is { } current &&
            current.TextArea.IsFocused && current.CaretOffset == expected;
    }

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

        await InvokeDefinitionAsync(shell, editor, UseOffset, fromMenu);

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

    private static async Task InvokeDefinitionAsync(UiShellHandle shell, TextEditor editor, int callOffset, bool fromMenu)
    {
        if (!fromMenu)
        {
            Press(shell.Window, RawInputModifiers.Alt);
            return;
        }
        var textView = editor.TextArea.TextView;
        textView.EnsureVisualLines();
        var location = editor.Document.GetLocation(callOffset + 3);
        var point = textView.GetVisualPosition(new TextViewPosition(location), VisualYPosition.TextMiddle) -
            textView.ScrollOffset + new Vector(2, 0);
        Click(shell.Window, textView.TranslatePoint(point, shell.Window)!.Value, MouseButton.Right);
        await UiTestHost.WaitForAsync(() => textView.ContextMenu is { IsOpen: true } menu &&
            menu.Items.OfType<MenuItem>().Any(item => item.Header as string == "Go to Definition" && item.Bounds.Width > 0));
        var definition = Assert.Single(textView.ContextMenu!.Items.OfType<MenuItem>(),
            item => item.Header as string == "Go to Definition");
        Assert.Contains(textView.ContextMenu.Items.OfType<MenuItem>(), item => item.Header as string == "Break on Command");
        var popup = TopLevel.GetTopLevel(definition)!;
        Click(popup, definition.TranslatePoint(new Point(definition.Bounds.Width / 2, definition.Bounds.Height / 2), popup)!.Value,
            MouseButton.Left);
    }

    [AvaloniaTheory]
    [InlineData("disk changed")]
    [InlineData("caret moved")]
    [InlineData("helper opened")]
    public async Task PendingDiskJumpCannotOpenAStaleOrSupersededTab(string interruption)
    {
        using var files = new DotSourcedDefinitionFiles();
        File.WriteAllText(files.Helper, files.DirtyHelper);
        var manager = new DelayedDefinitionSessions();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IPowerShellSessionManager>(manager));
        var owner = shell.ViewModel;
        await owner.OpenFolderAsync(files.Workspace, Token);
        await owner.OpenDocumentFromPathAsync(files.Main, Token);
        var caller = owner.SelectedDocument!;
        var (_, editor) = await FocusCallerAsync(shell, caller, UseOffset + 2);
        var count = owner.Documents.Count;

        Press(shell.Window, RawInputModifiers.Alt);
        await UiTestHost.WaitForAsync(() => !manager.Requests.IsEmpty);
        Assert.True(manager.Requests.TryDequeue(out var request));
        var witness = new PendingDiskWitness();
        var name = DotSourcedDefinitionFiles.Command;
        request.Reply.SetResult(new(new(files.Helper, files.DirtyHelper, 0), name,
            files.DirtyHelper.IndexOf(name, StringComparison.Ordinal)) { DiskWitness = witness });
        var verificationToken = await witness.Entered.Task.WaitAsync(TimeSpan.FromSeconds(8), Token);
        Assert.Equal(request.Token, verificationToken);

        var selected = caller;
        if (interruption == "caret moved")
        {
            editor.CaretOffset++;
            Assert.True(verificationToken.IsCancellationRequested);
        }
        else if (interruption == "helper opened")
        {
            await owner.OpenDocumentFromPathAsync(files.Helper, Token);
            selected = owner.SelectedDocument!;
            selected.Text = "# Different unsaved text";
            count++;
            Assert.True(verificationToken.IsCancellationRequested);
        }

        witness.Reply.SetResult(interruption != "disk changed");
        if (interruption == "disk changed")
        {
            await UiTestHost.WaitForAsync(() => owner.StatusText.StartsWith("The definition source changed", StringComparison.Ordinal));
        }
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Same(selected, owner.SelectedDocument);
        Assert.Equal(count, owner.Documents.Count);
        if (interruption == "helper opened")
        {
            Assert.Equal("# Different unsaved text", selected.Text);
        }
        else
        {
            Assert.DoesNotContain(owner.Documents, document => document.SourcePath == files.Helper);
        }
    }

    [AvaloniaFact]
    public async Task DelayedBufferResultCannotMoveAnEditedOrRetiredDocument()
    {
        const string source = "function Get-BufferWidget {}\nGet-BufferWidget";
        var call = source.LastIndexOf("Get-BufferWidget", StringComparison.Ordinal) + 2;
        var manager = new DelayedDefinitionSessions(captureBuffer: true);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IPowerShellSessionManager>(manager));
        var owner = shell.ViewModel;
        var caller = owner.SelectedDocument!;
        caller.Text = source;
        var originalRunspace = owner.SelectedRunspace!;
        await owner.NewRunspaceCommand.ExecuteAsync(null);
        var otherRunspace = owner.SelectedRunspace!;
        owner.SelectedRunspace = originalRunspace;

        foreach (var change in new Action[]
        {
            () => { caller.Text += "\n# changed"; caller.Text = source; },
            () => { owner.SelectedRunspace = otherRunspace; owner.SelectedRunspace = originalRunspace; }
        })
        {
            var (_, editor) = await FocusCallerAsync(shell, caller, call);
            Press(shell.Window, RawInputModifiers.Alt);
            await UiTestHost.WaitForAsync(() => !manager.BufferRequests.IsEmpty);
            Assert.True(manager.BufferRequests.TryDequeue(out var request));
            Assert.Equal(source, request.Source);
            Assert.Equal(call, request.Offset);
            Assert.False(request.Token.IsCancellationRequested);
            change();
            Assert.True(request.Token.IsCancellationRequested);
            request.Reply.SetResult(new("Get-BufferWidget", "function ".Length));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Same(caller, owner.SelectedDocument);
            Assert.Equal(call, editor.CaretOffset);
            Assert.False(owner.NavigateSourceBackCommand.CanExecute(null));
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

    public sealed record PendingBufferDefinition(string Source, int Offset, CancellationToken Token)
    {
        public TaskCompletionSource<BufferDefinitionLocation?> Reply { get; } = new();
    }

    private sealed class PendingDiskWitness : IDefinitionDiskWitness
    {
        public TaskCompletionSource<CancellationToken> Entered { get; } = new();
        public TaskCompletionSource<bool> Reply { get; } = new();

        public Task<bool> IsCurrentAsync(CancellationToken cancellationToken)
        {
            Entered.SetResult(cancellationToken);
            return Reply.Task;
        }
    }

    private sealed class DelayedDefinitionSessions(bool captureBuffer = false) : IPowerShellSessionManager
    {
        public ConcurrentQueue<PendingDefinition> Requests { get; } = new();
        public ConcurrentQueue<PendingBufferDefinition> BufferRequests { get; } = new();

        public Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken)
        {
            var session = DispatchProxy.Create<IPowerShellSession, DelayedDefinitionSession>();
            var proxy = (DelayedDefinitionSession)(object)session;
            proxy.Requests = Requests;
            proxy.BufferRequests = captureBuffer ? BufferRequests : null;
            return Task.FromResult(session);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public class DelayedDefinitionSession : DispatchProxy
    {
        public ConcurrentQueue<PendingDefinition> Requests { get; set; } = null!;
        public ConcurrentQueue<PendingBufferDefinition>? BufferRequests { get; set; }

        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name switch
        {
            "get_Name" => "definition-fixture",
            "get_ActiveLocalRunspaceId" => null,
            nameof(IPowerShellSession.GetBreakpointSnapshot) => Array.Empty<BreakpointInfo>(),
            nameof(IPowerShellSession.GetDrivesAsync) => Task.FromResult<IReadOnlyList<ProviderEntry>>([]),
            nameof(IPowerShellSession.GetPromptTextAsync) => Task.FromResult("PS> "),
            nameof(IPowerShellSession.DisposeAsync) => ValueTask.CompletedTask,
            nameof(IPowerShellSession.GetSourceTypeDefinitionAsync) => Task.FromResult(new SourceTypeDefinitionResult(false)),
            nameof(IPowerShellSession.GetBufferDefinitionAsync) => QueueBuffer(arguments!),
            nameof(IPowerShellSession.GetDotSourcedDefinitionAsync) => Queue(arguments!),
            nameof(IPowerShellSession.GetWorkspaceScriptDefinitionAsync) => Task.FromResult<WorkspaceScriptDefinitionLocation?>(null),
            _ => throw new NotSupportedException(method?.Name)
        };

        private Task<BufferDefinitionLocation?> QueueBuffer(object?[] arguments)
        {
            if (BufferRequests is null)
            {
                return Task.FromResult<BufferDefinitionLocation?>(null);
            }
            var request = new PendingBufferDefinition((string)arguments[0]!, (int)arguments[1]!, (CancellationToken)arguments[3]!);
            BufferRequests.Enqueue(request);
            return request.Reply.Task;
        }

        private Task<DotSourcedDefinitionLocation?> Queue(object?[] arguments)
        {
            var request = new PendingDefinition((DotSourcedDefinitionRequest)arguments[0]!, (CancellationToken)arguments[1]!);
            Requests.Enqueue(request);
            return request.Reply.Task;
        }
    }
}
