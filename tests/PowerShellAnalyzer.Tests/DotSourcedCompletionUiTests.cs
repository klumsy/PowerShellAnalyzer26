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
    public async Task ShippedJoinedHelperDemoCompletesAndNavigatesButRejectsAnOpenPopupAfterRebinding()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var owner = shell.ViewModel;
        window.Width = 1130;
        window.Height = 770;
        owner.AutoParse = false;
        var root = TestPaths.FindRepoRoot();
        var script = Path.Combine(root, "scripts", "66zw-Dot-Sourced-Helper-IntelliSense-Demo.ps1");
        var target = Path.Combine(root, "scripts", "RelayHelperDemo", "RelayCheckpoint.ps1");
        await owner.OpenFolderAsync(root, Token);
        await owner.OpenDocumentFromPathAsync(script, Token);
        var caller = owner.SelectedDocument!;
        var runspace = owner.SelectedRunspace!;
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        var original = caller.Text;
        var typo = original.Replace("North Pier", "NorthTypo", StringComparison.Ordinal);
        var cursor = typo.IndexOf("NorthTypo", StringComparison.Ordinal) + "North".Length;
        var (view, editor) = await SetCallerAsync(shell, caller, typo, cursor);
        ExplicitCompletion(window);
        await ExpectNorthAsync();
        await ChangeLiveBindingAsync("Set-Alias Join-Path Write-Output");
        Assert.True(view.IsCompletionWindowOpen);
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !view.IsCompletionWindowOpen);
        Assert.Equal(typo, caller.Text);
        await ChangeLiveBindingAsync("Remove-Item Alias:Join-Path");

        await SetCallerAsync(shell, caller, typo.Remove(cursor - 1, 1), cursor - 1);
        window.KeyTextInput("h");
        await ExpectNorthAsync();
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => caller.Text == original);
        editor.CaretOffset = original.IndexOf("North Pier", StringComparison.Ordinal) + 2;
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => window.GetVisualDescendants().OfType<CommandSignatureCard>().Any(card =>
            card.FindControl<TextBlock>("SignatureOrigin")?.Text == "Dot-sourced file | RelayHelperDemo/RelayCheckpoint.ps1" &&
            card.FindControl<TextBlock>("SignatureActiveParameter")?.Text == "-Station"));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "dot-sourced-joined-helper-signature.png", shell.ContentRoot)));

        editor.CaretOffset = original.IndexOf("Get-DemoRelayCheckpoint", StringComparison.Ordinal) + 3;
        Press(window, Key.F12, PhysicalKey.F12, RawInputModifiers.Alt);
        await UiTestHost.WaitForAsync(() => owner.SelectedDocument?.SourcePath == target && owner.SelectedDocument.CaretOffset == "function ".Length);
        Assert.Equal(original, caller.Text);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count > 0);

        async Task ExpectNorthAsync()
        {
            await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems.Contains("'North Pier'"));
            Assert.Equal(["'North Pier'"], view.VisibleCompletionItems);
        }

        async Task ChangeLiveBindingAsync(string command)
        {
            var events = await runspace.Session.ExecuteAsync(new(command), Token);
            await foreach (var item in events.ReadAllAsync(Token)) Assert.IsNotType<ErrorReceivedEvent>(item);
        }
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AcceptsAnExactQuotedHelperChoiceWithoutLoadingTheHelper(bool openDirtyHelper, bool pipeline)
    {
        using var files = new DotSourcedDefinitionFiles();
        const string declaration = "function Get-WorkspaceWidget { param([ValidateSet('Relay Lab','Relay Ready')][string]$Mode) }";
        if (!openDirtyHelper)
        {
            await File.WriteAllTextAsync(files.Helper, declaration, Token);
        }
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var owner = shell.ViewModel;
        shell.Window.Width = 1080;
        shell.Window.Height = 760;
        await owner.OpenFolderAsync(files.Workspace, Token);
        if (openDirtyHelper)
        {
            await owner.OpenDocumentFromPathAsync(files.Helper, Token);
            owner.SelectedDocument!.Text = declaration;
        }
        await owner.OpenDocumentFromPathAsync(files.Main, Token);
        var caller = owner.SelectedDocument!;
        const string setup = "$settings = @{ Region = 'Dock'; Limits = @(5; 12) }\n";
        const string options = "$labels = 'Relays', 'Stations'\n";
        var start = pipeline ? "function Invoke-Inventory {\n    begin {\n        " + setup + "        " + Import +
            "    }\n    process {\n        " + options + "        Get-WorkspaceWidget -Mode " :
            "function Invoke-Inventory {\n    " + setup + "    " + Import + "    " + options + "    Get-WorkspaceWidget -Mode ";
        var end = pipeline ? " | Out-Null # keep\n    }\n}\n" : " # keep\n}\n";
        var (view, editor) = await SetCallerAsync(shell, caller, start + "'RelayTypo'" + end, start.Length + "'Relay".Length);
        ExplicitCompletion(shell.Window);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems.Count == 2);
        Assert.Equal(["'Relay Lab'", "'Relay Ready'"], view.VisibleCompletionItems);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window,
            $"dot-sourced-{(pipeline ? "pipeline-" : "")}validate-set-{(openDirtyHelper ? "draft" : "disk")}.png", shell.ContentRoot)));
        Press(shell.Window, Key.Down, PhysicalKey.ArrowDown);
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(start + "'Relay Ready'" + end, caller.Text);
        Assert.Equal(start.Length + "'Relay Ready'".Length, editor.CaretOffset);
        Assert.Equal(openDirtyHelper, owner.Documents.Any(document => document.SourcePath == files.Helper));
        if (pipeline)
        {
            Press(shell.Window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
            await UiTestHost.WaitForAsync(() => shell.Window.GetVisualDescendants().OfType<CommandSignatureCard>()
                .Any(card => card.IsEffectivelyVisible));
            var card = shell.Window.GetVisualDescendants().OfType<CommandSignatureCard>().Single(item => item.IsEffectivelyVisible);
            Assert.Equal($"Dot-sourced {(openDirtyHelper ? "draft" : "file")} | Helpers.ps1", card.FindControl<TextBlock>("SignatureOrigin")!.Text);
            editor.CaretOffset = start.IndexOf(DotSourcedDefinitionFiles.Command, StringComparison.Ordinal) + 4;
            Press(shell.Window, Key.F12, PhysicalKey.F12, RawInputModifiers.Alt);
            await UiTestHost.WaitForAsync(() => owner.SelectedDocument?.SourcePath == files.Helper && owner.SelectedDocument.CaretOffset == "function ".Length);
            Assert.Equal(declaration, owner.SelectedDocument!.Text);
            Assert.Equal(start + "'Relay Ready'" + end, caller.Text);
        }
        Assert.False(File.Exists(files.ExecutedMarker));
        Assert.DoesNotContain(owner.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count > 0);
    }

    [AvaloniaTheory]
    [InlineData("Helpers.ps1")]
    [InlineData("lib/Inventory Tools/Helpers.ps1")]
    public async Task UnopenedSiblingCompletesInTheEditorAndDoesNotCreateATab(string relativePath)
    {
        using var files = new DotSourcedDefinitionFiles();
        var helper = NestedHelperPath(files, relativePath);
        await File.WriteAllTextAsync(helper, DiskSiblingCompletionTests.Declaration, Token);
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
        var import = $". \"$PSScriptRoot/{relativePath}\"\n";
        var command = import + DiskSiblingCompletionTests.DiskName;
        var partial = import + "Get-WorkspaceD";
        var (view, editor) = await SetCallerAsync(shell, caller, partial + "Typo" + Suffix, partial.Length);
        ExplicitCompletion(shell.Window);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal([DiskSiblingCompletionTests.DiskName], view.VisibleCompletionItems);
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(command + Suffix, caller.Text);
        Assert.Equal(command.Length, editor.CaretOffset);

        var parameter = command + " -";
        await SetCallerAsync(shell, caller, parameter + Suffix, parameter.Length);
        shell.Window.KeyTextInput("D");
        await UiTestHost.WaitForAsync(() => shell.Window.GetVisualDescendants()
            .OfType<CompletionCandidateRow>().Any(row => row.Bounds.Width > 0));
        Assert.Equal(["-Destination", "-Detail"], view.VisibleCompletionItems);
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(shell.Window);
        Assert.Contains(relativePath, details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window,
            relativePath.Contains('/') ? "dot-sourced-nested-disk-completion.png" : "dot-sourced-disk-sibling-completion.png", shell.ContentRoot)));
        Press(shell.Window, Key.Down, PhysicalKey.ArrowDown);
        Press(shell.Window, Key.Enter, PhysicalKey.Enter);

        Assert.Equal(parameter + "Detail" + Suffix, caller.Text);
        Assert.Equal((parameter + "Detail").Length, editor.CaretOffset);
        Assert.DoesNotContain(owner.Documents, document => document.SourcePath == helper);
        Assert.Equal(readsBefore, reads.ReadCount);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count > 0);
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

    [AvaloniaTheory]
    [InlineData("Helpers.ps1", false, false)]
    [InlineData("lib/Inventory Tools/Helpers.ps1", false, false)]
    [InlineData("lib/Inventory Tools/Helpers.ps1", true, false)]
    [InlineData("lib/Inventory Tools/Helpers.ps1", true, true)]
    public async Task InsertsNamesAndParametersFromDirtySiblingWithoutOpeningOrRunningScripts(string relativePath, bool viaGraph, bool inFunction)
    {
        using var files = new DotSourcedDefinitionFiles();
        var reads = new CountingWorkspaceFiles();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(reads));
        shell.Window.Width = 1080;
        shell.Window.Height = 760;
        var owner = shell.ViewModel;
        var helper = NestedHelperPath(files, relativePath);
        if (helper != files.Helper)
        {
            File.Copy(files.Helper, helper);
        }
        if (viaGraph)
        {
            File.WriteAllText(files.Helper, "function Get-WorkspaceWidget { param($Previous) }");
            File.WriteAllText(Path.Combine(files.Workspace, "lib", "Loader.ps1"),
                ". \"$PSScriptRoot/Inventory Tools/Helpers.ps1\"\nfunction Invoke-WorkspaceLoader {}");
        }
        var (caller, sibling) = await OpenPairAsync(shell, files, helper);
        sibling.Text = files.DirtyHelper.Replace("param($Name)", "param([string]$Name, [string]$Note)", StringComparison.Ordinal);
        var readCount = reads.ReadCount;
        var runspace = owner.SelectedRunspace!;
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        var imports = viaGraph ? Import + ". \"$PSScriptRoot/lib/Loader.ps1\"\n" : $". \"$PSScriptRoot/{relativePath}\"\n";
        var import = inFunction
            ? "function Invoke-Inventory {\n    param([string]$Group = 'stations')\n\n    " +
              imports.Replace("\n", "\n    ", StringComparison.Ordinal)
            : imports;
        var suffix = inFunction ? Suffix + "\n}\n" : Suffix;
        var query = import + "Get-WorkspaceW";
        var command = import + "Get-WorkspaceWidget";
        var (view, editor) = await SetCallerAsync(shell, caller, query + "Typo -Name demo" + suffix, query.Length);
        ExplicitCompletion(shell.Window);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(["Get-WorkspaceWidget"], view.VisibleCompletionItems);
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(command + " -Name demo" + suffix, caller.Text);
        Assert.Equal(command.Length, editor.CaretOffset);

        var prefix = command + " -";
        await SetCallerAsync(shell, caller, prefix + suffix, prefix.Length);
        shell.Window.KeyTextInput("N");
        await UiTestHost.WaitForAsync(() => shell.Window.GetVisualDescendants()
            .OfType<CompletionCandidateRow>().Any(row => row.Bounds.Width > 0));
        Assert.Equal(["-Name", "-Note"], view.VisibleCompletionItems);
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(shell.Window);
        Assert.Contains(relativePath, details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window,
            inFunction ? "function-local-import-completion.png" : viaGraph ? "dot-sourced-graph-completion.png" :
                relativePath.Contains('/') ? "dot-sourced-nested-draft-completion.png" :
                "dot-sourced-completion.png", shell.ContentRoot)));

        Press(shell.Window, Key.Down, PhysicalKey.ArrowDown);
        Press(shell.Window, Key.Enter, PhysicalKey.Enter);
        Assert.Equal(prefix + "Note" + suffix, caller.Text);
        Assert.Equal((prefix + "Note").Length, editor.CaretOffset);
        Assert.False(view.IsCompletionWindowOpen);
        Assert.Same(caller, owner.SelectedDocument);
        Assert.True(sibling.IsDirty);
        Assert.Contains("[string]$Note", sibling.Text);
        Assert.Equal(readCount, reads.ReadCount);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count > 0);
        Assert.False(File.Exists(files.ExecutedMarker));

        if (relativePath.Contains('/'))
        {
            var signatureText = command + " -Note ";
            await SetCallerAsync(shell, caller, signatureText + suffix, signatureText.Length);
            Press(shell.Window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
            await UiTestHost.WaitForAsync(() => shell.Window.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                label.Name == "SignatureOrigin" && label.IsEffectivelyVisible && label.Text == "Dot-sourced draft | " + relativePath));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window,
                inFunction ? "function-local-import-signature.png" : viaGraph ? "dot-sourced-graph-signature.png" :
                    "dot-sourced-nested-signature.png", shell.ContentRoot)));

            Press(shell.Window, Key.Escape, PhysicalKey.Escape);
            editor.CaretOffset = import.Length + 2;
            Press(shell.Window, Key.F12, PhysicalKey.F12, RawInputModifiers.Alt);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(owner.SelectedDocument, sibling));
            Assert.Equal(sibling.Text.IndexOf("Get-WorkspaceWidget", StringComparison.Ordinal), sibling.CaretOffset);
            Assert.Equal(readCount, reads.ReadCount);
            Assert.False(File.Exists(files.ExecutedMarker));
            if (viaGraph)
            {
                Assert.DoesNotContain(owner.Documents, document => document.Title == "Loader.ps1");
            }
        }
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
        UiShellHandle shell, DotSourcedDefinitionFiles files, string? helper = null)
    {
        var owner = shell.ViewModel;
        await owner.OpenFolderAsync(files.Workspace, Token);
        await owner.OpenDocumentFromPathAsync(helper ?? files.Helper, Token);
        var sibling = owner.SelectedDocument!;
        await owner.OpenDocumentFromPathAsync(files.Main, Token);
        return (owner.SelectedDocument!, sibling);
    }

    private static string NestedHelperPath(DotSourcedDefinitionFiles files, string relativePath)
    {
        var path = Path.Combine(files.Workspace, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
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
