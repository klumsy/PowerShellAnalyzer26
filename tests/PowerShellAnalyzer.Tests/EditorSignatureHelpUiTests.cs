using System.Collections.Concurrent;
using System.Threading.Channels;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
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

public sealed class EditorSignatureHelpUiTests
{
    private const string Prefix = "# keep this line\nGet-Item -Path './alpha'";
    private const string Draft = Prefix + " | Out-String\n# keep this too";
    private const string SiblingPrefix = "# Keep this line\n. \"$PSScriptRoot/Helpers.ps1\"\nGet-WorkspaceWidget -Title ";
    private const string SiblingDraft = SiblingPrefix + "'sample' # Keep this suffix";
    private const string DirtySibling = """
        function Get-WorkspaceWidget {
            param([Alias('Title')][string]$DirtyName, [switch]$Force)
            throw 'Do not run this helper'
        }
        """;

    [AvaloniaFact]
    public async Task ShortcutBrowsesAdvancedDraftSetsWithoutExecutingOrEditingTheBuffer()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 1024;
        shell.Window.Height = 760;
        var runspace = shell.ViewModel.SelectedRunspace!;
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        const string beforeCaret = """
            function Get-PsaDraftWidget {
                [CmdletBinding(DefaultParameterSetName = 'ByName')]
                param(
                    [Parameter(ParameterSetName = 'ByName', Mandatory, Position = 0, ValueFromPipeline)][string]$Name,
                    [Parameter(ParameterSetName = 'ById', Position = 0)][int]$Id,
                    [switch]$Force
                )
                throw 'The function must not run'
            }

            Get-PsaDraftWidget 'sample'
            """;
        const string draft = beforeCaret + " -Force | Out-String\n# leave this here";
        var document = shell.ViewModel.SelectedDocument!;
        document.Text = draft;
        document.CaretOffset = beforeCaret.Length;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        Assert.True(editor.FocusEditor());

        Press(shell, Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => FindCard(shell) is { Bounds.Height: > 0 });
        var card = FindCard(shell)!;
        Assert.Equal("Get-PsaDraftWidget", card.FindControl<TextBlock>("SignatureCommandName")!.Text);
        var origin = card.FindControl<TextBlock>("SignatureOrigin")!;
        Assert.Equal("Editor draft", origin.Text);
        Assert.True(origin.IsVisible && origin.Bounds.Height > 0);
        Assert.Equal("ByName (default)", card.FindControl<TextBlock>("SignatureSetLabel")!.Text);
        Assert.Equal("-Name", card.FindControl<TextBlock>("SignatureActiveParameter")!.Text);
        Assert.Contains("Accepts pipeline input", card.GetVisualDescendants().OfType<TextBlock>()
            .Single(text => text.Text?.StartsWith("String | Required", StringComparison.Ordinal) == true).Text);
        Assert.Contains("[-Force]", card.FindControl<TextBlock>("SignatureSyntax")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-draft-signature-help.png", shell.ContentRoot)));

        Press(shell, Key.PageDown, PhysicalKey.PageDown);
        await UiTestHost.WaitForAsync(() => card.FindControl<TextBlock>("SignatureSetLabel")!.Text == "ById");
        Assert.Equal("-Id", card.FindControl<TextBlock>("SignatureActiveParameter")!.Text);
        Assert.Equal(draft, document.Text);
        Assert.Equal(beforeCaret.Length, document.CaretOffset);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task ShortcutShowsTheSignatureOfTheDraftInTheCurrentFunctionBody()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 1080;
        shell.Window.Height = 780;
        var runspace = shell.ViewModel.SelectedRunspace!;
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        const string beforeCaret = """
            function Get-PsaScopedWidget { param($RootPath) }

            function Invoke-Outer {
                function Invoke-Inner {
                    function Get-PsaScopedWidget {
                        param([string]$LocalPath, [switch]$Force)
                        throw 'Do not run the draft'
                    }

                    Get-PsaScopedWidget -LocalPath 'sample'
            """;
        const string draft = beforeCaret + " | Out-Null\n    }\n}";
        var document = shell.ViewModel.SelectedDocument!;
        document.Text = draft;
        document.CaretOffset = beforeCaret.Length;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        Assert.True(view.FocusEditor());

        Press(shell, Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => FindCard(shell) is { Bounds.Height: > 0 });
        var card = FindCard(shell)!;
        Assert.Equal("Get-PsaScopedWidget", card.FindControl<TextBlock>("SignatureCommandName")!.Text);
        Assert.Equal("Editor draft", card.FindControl<TextBlock>("SignatureOrigin")!.Text);
        Assert.Equal("-LocalPath", card.FindControl<TextBlock>("SignatureActiveParameter")!.Text);
        var syntax = card.FindControl<TextBlock>("SignatureSyntax")!.Text;
        Assert.Contains("[-Force]", syntax);
        Assert.DoesNotContain("RootPath", syntax);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "nested-draft-signature-help.png", shell.ContentRoot)));

        Press(shell, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => FindCard(shell) is not { Bounds.Height: > 0 });
        Assert.Equal(draft, document.Text);
        Assert.Equal(beforeCaret.Length, document.CaretOffset);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task ShortcutShowsTheDirtyDotSourcedHelperSignatureWithoutEditingOrExecuting()
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 1080;
        shell.Window.Height = 780;
        var (caller, sibling) = await OpenSiblingDraftsAsync(shell, files);
        var runspace = shell.ViewModel.SelectedRunspace!;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        Assert.True(view.FocusEditor());

        Press(shell, Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => FindCard(shell) is { Bounds.Height: > 0 });
        var card = FindCard(shell)!;
        Assert.Equal("Dot-sourced draft | Helpers.ps1", card.FindControl<TextBlock>("SignatureOrigin")!.Text);
        Assert.Equal("Get-WorkspaceWidget", card.FindControl<TextBlock>("SignatureCommandName")!.Text);
        Assert.Equal("-DirtyName", card.FindControl<TextBlock>("SignatureActiveParameter")!.Text);
        Assert.Contains("[-Force]", card.FindControl<TextBlock>("SignatureSyntax")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-dot-sourced-signature-help.png", shell.ContentRoot)));
        Assert.Same(caller, shell.ViewModel.SelectedDocument);
        Assert.Equal(SiblingDraft, caller.Text);
        Assert.Equal(SiblingPrefix.Length, caller.CaretOffset);
        Assert.Equal(DirtySibling, sibling.Text);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
        Assert.False(File.Exists(files.ExecutedMarker));

        sibling.Text = DirtySibling.Replace("DirtyName", "EditedName", StringComparison.Ordinal);
        Assert.Null(FindCard(shell));
        Press(shell, Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => FindCard(shell)?.FindControl<TextBlock>("SignatureActiveParameter")?.Text == "-EditedName");
        shell.ViewModel.Documents.Remove(sibling);
        Assert.Null(FindCard(shell));
    }

    [AvaloniaFact]
    public async Task ShortcutShowsASavedDotSourcedFileWithoutOpeningATabAndPrefersItOnlyWhileClosed()
    {
        using var files = new DotSourcedDefinitionFiles();
        var marker = files.ExecutedMarker.Replace("'", "''", StringComparison.Ordinal);
        var saved = DirtySibling.Replace("DirtyName", "SavedName", StringComparison.Ordinal)
            .Replace("throw 'Do not run this helper'", $"[IO.File]::WriteAllText('{marker}', 'ran')", StringComparison.Ordinal);
        await File.WriteAllTextAsync(files.Helper, saved, TestContext.Current.CancellationToken);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 1080;
        shell.Window.Height = 780;
        var owner = shell.ViewModel;
        var caller = await OpenCallerForSiblingAsync(shell, files);
        var runspace = owner.SelectedRunspace!;
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        Assert.True(UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window).FocusEditor());

        Press(shell, Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => FindCard(shell) is { Bounds.Height: > 0 });
        var card = FindCard(shell)!;
        Assert.Equal("Dot-sourced file | Helpers.ps1", card.FindControl<TextBlock>("SignatureOrigin")!.Text);
        Assert.Equal("-SavedName", card.FindControl<TextBlock>("SignatureActiveParameter")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-disk-sibling-signature-help.png", shell.ContentRoot)));
        Assert.DoesNotContain(owner.Documents, document => document.SourcePath == files.Helper);
        Assert.Same(caller, owner.SelectedDocument);
        Assert.Equal(SiblingDraft, caller.Text);
        Assert.Equal(SiblingPrefix.Length, caller.CaretOffset);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
        Assert.False(File.Exists(files.ExecutedMarker));

        await owner.OpenDocumentFromPathAsync(files.Helper, TestContext.Current.CancellationToken);
        Assert.Null(FindCard(shell));
        owner.SelectedDocument!.Text = DirtySibling;
        owner.SelectedDocument = caller;
        Assert.True(UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window).FocusEditor());
        Press(shell, Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => FindCard(shell)?.FindControl<TextBlock>("SignatureActiveParameter")?.Text == "-DirtyName");
        Assert.Equal("Dot-sourced draft | Helpers.ps1", FindCard(shell)!.FindControl<TextBlock>("SignatureOrigin")!.Text);
    }

    [AvaloniaFact]
    public async Task OpeningTheHelperCancelsAPendingDiskSignatureEvenAfterReturningToTheCaller()
    {
        using var files = new DotSourcedDefinitionFiles();
        var session = new DelayedSignatureSession();
        await using var shell = await LaunchAsync(session);
        var owner = shell.ViewModel;
        var caller = await OpenCallerForSiblingAsync(shell, files);
        Assert.True(UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window).FocusEditor());
        var pending = await RequestAsync(shell, session);
        Assert.Empty(Assert.IsType<WorkspaceSignatureHelpRequest>(pending.Workspace).OpenScripts);
        Assert.False(pending.Token.IsCancellationRequested);

        await owner.OpenDocumentFromPathAsync(files.Helper, TestContext.Current.CancellationToken);
        owner.SelectedDocument!.Text = DirtySibling;
        owner.SelectedDocument = caller;
        Assert.True(UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window).FocusEditor());
        Assert.True(pending.Token.IsCancellationRequested);
        pending.Reply.SetResult(CreateHelp("Get-WorkspaceWidget") with
        {
            Source = CommandSignatureSource.DotSourcedDisk,
            SourceFileName = "Helpers.ps1"
        });
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Null(FindCard(shell));
        Assert.Equal(SiblingDraft, caller.Text);
    }

    [AvaloniaFact]
    public async Task PendingDotSourcedHelpIsRejectedAfterSiblingOrWorkspaceChanges()
    {
        using var files = new DotSourcedDefinitionFiles();
        var session = new DelayedSignatureSession();
        await using var shell = await LaunchAsync(session);
        var owner = shell.ViewModel;
        var (caller, sibling) = await OpenSiblingDraftsAsync(shell, files);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        Assert.True(view.FocusEditor());

        var edited = await StartAsync();
        sibling.Text += "\n# changed";
        sibling.Text = DirtySibling;
        await RejectAsync(edited);

        var closed = await StartAsync();
        owner.Documents.Remove(sibling);
        await RejectAsync(closed);

        await owner.OpenDocumentFromPathAsync(files.Helper, TestContext.Current.CancellationToken);
        sibling = owner.SelectedDocument!;
        sibling.Text = DirtySibling;
        owner.SelectedDocument = caller;
        view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        Assert.True(view.FocusEditor());
        var moved = await StartAsync();
        await owner.OpenFolderAsync(files.Root, TestContext.Current.CancellationToken);
        await RejectAsync(moved);

        async Task<SignatureRequest> StartAsync()
        {
            var pending = await RequestAsync(shell, session);
            var workspace = Assert.IsType<WorkspaceSignatureHelpRequest>(pending.Workspace);
            Assert.Equal(files.Workspace, workspace.WorkspaceRoot);
            Assert.Equal(SiblingDraft, workspace.Caller.Text);
            Assert.Equal(SiblingPrefix.Length, workspace.CaretOffset);
            var snapshot = Assert.Single(workspace.OpenScripts);
            Assert.Equal(files.Helper, snapshot.SourcePath);
            Assert.Equal(sibling.TextRevision, snapshot.Revision);
            Assert.Equal(DirtySibling, snapshot.Text);
            Assert.False(pending.Token.IsCancellationRequested);
            return pending;
        }

        async Task RejectAsync(SignatureRequest pending)
        {
            Assert.True(pending.Token.IsCancellationRequested);
            pending.Reply.SetResult(CreateHelp("Get-WorkspaceWidget") with
            {
                Source = CommandSignatureSource.DotSourcedDraft,
                SourceFileName = "Helpers.ps1"
            });
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Null(FindCard(shell));
            Assert.Equal(SiblingDraft, caller.Text);
        }
    }

    [AvaloniaFact]
    public async Task RealPowerShellMetadataUsesTheCommandInTheCurrentPipelineStage()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 1024;
        shell.Window.Height = 760;
        await UiTestHost.WaitForAsync(() => shell.ViewModel.SelectedRunspace!.ProviderItems.Count > 0);
        const string beforeCaret = "#region @1 Process report\n$result = Get-Process -Name 'pwsh'";
        const string draft = beforeCaret + " |\n    Select-Object Name, Id, CPU\n$result\n#endregion\n";
        var document = shell.ViewModel.SelectedDocument!;
        document.Text = draft;
        document.CaretOffset = beforeCaret.Length;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        Assert.True(editor.FocusEditor());

        Press(shell, Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => FindCard(shell) is { Bounds.Height: > 0 });
        var card = FindCard(shell)!;
        Assert.Equal("Get-Process", card.FindControl<TextBlock>("SignatureCommandName")!.Text);
        Assert.Equal("-Name", card.FindControl<TextBlock>("SignatureActiveParameter")!.Text);
        Assert.Equal(draft, document.Text);
        Assert.DoesNotContain(shell.ViewModel.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-signature-sdk.png", shell.ContentRoot)));
    }

    [AvaloniaFact]
    public async Task ShortcutReplacesCompletionWithAnAnchoredCardAndPagesWithoutEditing()
    {
        var session = new DelayedSignatureSession();
        await using var shell = await LaunchAsync(session);
        shell.Window.Width = 720;
        var document = shell.ViewModel.SelectedDocument!;
        var (view, editor) = SetDraft(shell);

        Press(shell, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.NotEmpty(view.VisibleCompletionItems);

        var request = await RequestAsync(shell, session);
        Assert.False(view.IsCompletionWindowOpen);
        Assert.Equal(Draft, request.Text);
        Assert.Equal(Prefix.Length, request.Caret);
        request.Reply.SetResult(CreateHelp());
        await UiTestHost.WaitForAsync(() => FindCard(shell) is { Bounds.Width: > 0, Bounds.Height: > 0 });
        var card = FindCard(shell)!;
        var setLabel = card.FindControl<TextBlock>("SignatureSetLabel")!;
        Assert.Contains("PathSet", setLabel.Text);
        AssertAnchoredBelowCaret(view, editor, card);
        AssertDraftUnchanged();

        Press(shell, Key.PageDown, PhysicalKey.PageDown);
        Assert.Equal("LiteralSet", setLabel.Text);
        Assert.Same(card, FindCard(shell));
        AssertDraftUnchanged();
        Press(shell, Key.PageUp, PhysicalKey.PageUp);
        Assert.Contains("PathSet", setLabel.Text);
        AssertDraftUnchanged();

        var next = Assert.Single(card.GetVisualDescendants().OfType<Button>(),
            button => AutomationProperties.GetName(button) == "Next parameter set");
        var buttonCenter = next.TranslatePoint(next.Bounds.Center - next.Bounds.Position, shell.Window)!.Value;
        shell.Window.MouseDown(buttonCenter, MouseButton.Left);
        shell.Window.MouseUp(buttonCenter, MouseButton.Left);
        Assert.Equal("LiteralSet", setLabel.Text);
        AssertDraftUnchanged();
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-signature-help.png", shell.ContentRoot)));

        Press(shell, Key.Escape, PhysicalKey.Escape);
        Assert.Null(FindCard(shell));
        AssertDraftUnchanged();

        void AssertDraftUnchanged()
        {
            Assert.True(editor.TextArea.IsFocused);
            Assert.Equal(Draft, editor.Text);
            Assert.Equal(Draft, document.Text);
            Assert.Equal(Prefix.Length, editor.CaretOffset);
            Assert.False(view.IsCompletionWindowOpen);
        }
    }

    [AvaloniaFact]
    public async Task PendingHelpIsCanceledWhenItsContextChangesEvenIfTheContextIsRestored()
    {
        var session = new DelayedSignatureSession();
        await using var shell = await LaunchAsync(session);
        var owner = shell.ViewModel;
        var document = owner.SelectedDocument!;
        var runspace = owner.SelectedRunspace!;
        owner.NewDocumentCommand.Execute(null);
        var otherDocument = owner.SelectedDocument!;
        await owner.NewRunspaceCommand.ExecuteAsync(null);
        var otherRunspace = owner.SelectedRunspace!;
        owner.SelectedDocument = document;
        owner.SelectedRunspace = runspace;
        var commandBox = UiTestHost.FindRequiredDescendant<TextBox>(shell.Window, "CommandBox");
        var (view, editor) = SetDraft(shell);

        foreach (var invalidate in new Action[]
        {
            () => { editor.CaretOffset--; editor.CaretOffset++; },
            () => { editor.Document.Insert(0, "#"); editor.Document.Remove(0, 1); },
            () => { Assert.True(commandBox.Focus()); Assert.True(view.FocusEditor()); },
            () => { owner.SelectedRunspace = otherRunspace; owner.SelectedRunspace = runspace; },
            () => { runspace.IsBusy = true; runspace.IsBusy = false; },
            () => { owner.SelectedDocument = otherDocument; owner.SelectedDocument = document; },
            () => Press(shell, Key.Escape, PhysicalKey.Escape)
        })
        {
            (view, editor) = SetDraft(shell);
            var pending = await RequestAsync(shell, session);
            Assert.False(pending.Token.IsCancellationRequested);

            invalidate();
            Assert.True(pending.Token.IsCancellationRequested);
            (view, editor) = SetDraft(shell);
            pending.Reply.SetResult(CreateHelp());
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Null(FindCard(shell));
            Assert.Equal(Draft, document.Text);
            Assert.Equal(Prefix.Length, editor.CaretOffset);
        }

        var empty = await RequestAsync(shell, session);
        empty.Reply.SetResult(CreateHelp() with { Signatures = [] });
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Null(FindCard(shell));

        var superseded = await RequestAsync(shell, session);
        var latest = await RequestAsync(shell, session);
        Assert.True(superseded.Token.IsCancellationRequested);
        latest.Reply.SetResult(CreateHelp());
        await UiTestHost.WaitForAsync(() => FindCard(shell) is not null);
        var latestCard = FindCard(shell);
        superseded.Reply.SetResult(CreateHelp("Old-Command"));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Same(latestCard, FindCard(shell));

        owner.SelectedRunspace = otherRunspace;
        Assert.Null(FindCard(shell));
        Assert.Equal(Draft, document.Text);
        Assert.Equal(Prefix.Length, editor.CaretOffset);
    }

    private static async Task<(DocumentTabViewModel Caller, DocumentTabViewModel Sibling)> OpenSiblingDraftsAsync(
        UiShellHandle shell, DotSourcedDefinitionFiles files)
    {
        var owner = shell.ViewModel;
        var cancellationToken = TestContext.Current.CancellationToken;
        await owner.OpenFolderAsync(files.Workspace, cancellationToken);
        await owner.OpenDocumentFromPathAsync(files.Helper, cancellationToken);
        var sibling = owner.SelectedDocument!;
        sibling.Text = DirtySibling;
        return (await OpenCallerForSiblingAsync(shell, files, openWorkspace: false), sibling);
    }

    private static async Task<DocumentTabViewModel> OpenCallerForSiblingAsync(
        UiShellHandle shell, DotSourcedDefinitionFiles files, bool openWorkspace = true)
    {
        var owner = shell.ViewModel;
        var cancellationToken = TestContext.Current.CancellationToken;
        if (openWorkspace)
        {
            await owner.OpenFolderAsync(files.Workspace, cancellationToken);
        }
        await owner.OpenDocumentFromPathAsync(files.Main, cancellationToken);
        var caller = owner.SelectedDocument!;
        caller.Text = SiblingDraft;
        caller.CaretOffset = SiblingPrefix.Length;
        return caller;
    }

    private static Task<UiShellHandle> LaunchAsync(DelayedSignatureSession session) =>
        UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IPowerShellSessionManager>(session));

    private static (DocumentEditorView View, TextEditor Editor) SetDraft(UiShellHandle shell)
    {
        var document = shell.ViewModel.SelectedDocument!;
        document.Text = Draft;
        document.CaretOffset = Prefix.Length;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        Assert.True(view.FocusEditor());
        return (view, editor);
    }

    private static async Task<SignatureRequest> RequestAsync(UiShellHandle shell, DelayedSignatureSession session)
    {
        Press(shell, Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => !session.Requests.IsEmpty);
        Assert.True(session.Requests.TryDequeue(out var request));
        return request;
    }

    private static void AssertAnchoredBelowCaret(DocumentEditorView view, TextEditor editor, CommandSignatureCard card)
    {
        var overlay = view.FindControl<Canvas>("SignatureHelpOverlay")!;
        var textView = editor.TextArea.TextView;
        var caret = textView.GetVisualPosition(editor.TextArea.Caret.Position, VisualYPosition.TextBottom) - textView.ScrollOffset;
        var anchor = textView.TranslatePoint(caret, overlay)!.Value;
        var origin = card.TranslatePoint(default, overlay)!.Value;
        Assert.InRange(origin.Y - anchor.Y, 2, 6);
        Assert.InRange(origin.X, 0, anchor.X + 1);
        Assert.InRange(origin.X + card.Bounds.Width, anchor.X - 6, overlay.Bounds.Width);
        Assert.InRange(origin.Y + card.Bounds.Height, 1, overlay.Bounds.Height);
    }

    private static CommandSignatureCard? FindCard(UiShellHandle shell) =>
        shell.Window.GetVisualDescendants().OfType<CommandSignatureCard>().SingleOrDefault();

    private static CommandSignatureHelp CreateHelp(string command = "Get-Item") => new(command, command, "Fixture",
    [
        new("PathSet", $"{command} [-Path] <String[]> [-Filter <String>]", true, "Path",
            [new("Path", "String[]", true, 0, true), new("Filter", "String", false, null, false)]),
        new("LiteralSet", $"{command} -LiteralPath <String[]>", false, "LiteralPath",
            [new("LiteralPath", "String[]", true, null, true)])
    ]);

    private static void Press(UiShellHandle shell, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None) =>
        shell.Window.KeyPress(key, modifiers, physicalKey, null);

    private sealed record SignatureRequest(string Text, int Caret, CancellationToken Token, WorkspaceSignatureHelpRequest? Workspace = null)
    {
        // Complete on demand despite cancellation to exercise the editor's own generation checks.
        public TaskCompletionSource<CommandSignatureHelp?> Reply { get; } = new();
    }

    private sealed class DelayedSignatureSession : IPowerShellSession, IPowerShellSessionManager
    {
        public ConcurrentQueue<SignatureRequest> Requests { get; } = new();
        public string Name => "editor-signature-fixture";

        public Task<CommandSignatureHelp?> GetCommandSignatureHelpAsync(
            string scriptText, int cursorIndex, CancellationToken cancellationToken)
        {
            var request = new SignatureRequest(scriptText, cursorIndex, cancellationToken);
            Requests.Enqueue(request);
            return request.Reply.Task;
        }

        public Task<CommandSignatureHelp?> GetEditorCommandSignatureHelpAsync(
            WorkspaceSignatureHelpRequest workspace, CancellationToken cancellationToken)
        {
            var request = new SignatureRequest(workspace.Caller.Text, workspace.CaretOffset, cancellationToken, workspace);
            Requests.Enqueue(request);
            return request.Reply.Task;
        }

        public Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken) => Task.FromResult<IPowerShellSession>(this);
        public IReadOnlyList<BreakpointInfo> GetBreakpointSnapshot() => [];
        public Task<IReadOnlyList<ProviderEntry>> GetDrivesAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ProviderEntry>>([]);
        public Task<IReadOnlyList<CompletionItem>> CompleteAsync(string scriptText, int cursorIndex, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CompletionItem>>([]);
        public Task<IReadOnlyList<CompletionItem>> CompleteEditorAsync(string scriptText, int cursorIndex, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CompletionItem>>([new("would-edit", "would-edit", "Test completion", cursorIndex, 0)]);
        public Task<string> GetPromptTextAsync(CancellationToken cancellationToken) => Task.FromResult("PS> ");
        public Task<IReadOnlyList<ParseIssue>> ParseAsync(string scriptText, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ParseIssue>>([]);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<AliasExpansion?> GetAliasExpansionAsync(string scriptText, int caretOffset, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ChannelReader<SessionEvent>> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task StopAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<CompletionItem>> CompletePausedDebuggerAsync(DebugStopInfo stop, string scriptText, int cursorIndex, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<HelpContent> GetHelpAsync(string commandName, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<ProviderEntry>> GetChildrenAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<BreakpointInfo?> ToggleLineBreakpointAsync(string sourcePath, int line, int column, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<BreakpointInfo> AddLineBreakpointAsync(string sourcePath, int line, CancellationToken cancellationToken,
            bool deferBinding) => throw new NotSupportedException();
        public Task<bool> SetBreakpointEnabledAsync(int breakpointId, bool enabled, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> SetLineBreakpointConditionAsync(int breakpointId, string? condition, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> RemoveBreakpointAsync(int breakpointId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ResumeDebuggerAsync(DebugResumeActionKind action, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ExecutionSummary> ExecuteDebuggerCommandAsync(string commandText, int frameIndex, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<DebuggerWatchResult> EvaluatePausedWatchAsync(string expression, int frameIndex, DebuggerWatchEvaluationMode mode, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<ExecutionSummary> ExecuteWatchExpressionAsync(string expression, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ObjectInspectionSnapshot?> InspectObjectAsync(object target, bool previewOnly, DebugStopInfo? debuggerStop, int debuggerFrame,
            CancellationToken cancellationToken, bool evaluateDeferred) => throw new NotSupportedException();
        public Task SetInspectablePropertyAsync(object target, string propertyName, object? value, CancellationToken cancellationToken,
            DebugStopInfo? debuggerStop, int debuggerFrame) => throw new NotSupportedException();
    }
}
