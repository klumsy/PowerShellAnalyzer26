using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using AvaloniaEdit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.Application.Abstractions;

namespace PowerShellAnalyzer.Tests;

public sealed partial class DirtyDocumentUiTests
{
    [AvaloniaFact]
    public async Task SaveConflictKeepsTheDraftAndSamePathSaveAsCannotBypassIt()
    {
        using var files = new Workspace();
        var alias = Path.Combine(files.Root.FullName, ".", Path.GetFileName(files.Script));
        var destination = Path.Combine(files.Root.FullName, "draft-copy.ps1");
        var picker = new SavePicker { Reply = () => Task.FromResult<string?>(alias) };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
        var window = shell.Window;
        var vm = shell.ViewModel;
        var token = TestContext.Current.CancellationToken;
        window.Width = 800;
        await UiTestHost.WaitForAsync(() => vm.SelectedRunspace?.ProviderItems.Count > 0);
        await vm.OpenFolderAsync(files.Root.FullName, token);
        await vm.OpenDocumentFromPathAsync(files.Script, token);
        var target = vm.SelectedDocument!;
        var row = Assert.Single(vm.FileExplorerItems);
        await TypeAsync(window, target, "# keep my draft");
        var draft = target.Text;
        var revision = target.TextRevision;
        const string external = "'external version'\n";
        await File.WriteAllTextAsync(files.Script, external, token);

        KeyPress(window, Key.S, PhysicalKey.S, RawInputModifiers.Control);
        await DrainCloseReviewAsync(vm);
        var status = window.FindControl<TextBlock>("WorkbenchStatusText")!;
        await UiTestHost.WaitForAsync(() => status.Text?.StartsWith("Save conflict", StringComparison.Ordinal) == true);
        Assert.Contains("changed on disk", status.Text);
        Assert.Contains("Save As to a new file, or use File > Revert File", status.Text);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        Assert.True(editor.TextArea.IsFocused);
        Assert.Equal(draft, editor.Text);
        Assert.Equal(revision, target.TextRevision);
        Assert.True(target.IsDirty);
        Assert.True(row.IsDirty);
        Assert.Equal(Workspace.Original, target.LastSavedText);
        Assert.Equal(external, await File.ReadAllTextAsync(files.Script, token));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "save-conflict-800.png", shell.ContentRoot)));

        KeyPress(window, Key.S, PhysicalKey.S, RawInputModifiers.Control | RawInputModifiers.Shift);
        await DrainCloseReviewAsync(vm);
        Assert.Single(picker.SuggestedNames);
        Assert.Equal(files.Script, target.SourcePath);
        Assert.True(target.IsDirty);
        Assert.Equal(external, await File.ReadAllTextAsync(files.Script, token));

        picker.Reply = () => Task.FromResult<string?>(destination);
        KeyPress(window, Key.S, PhysicalKey.S, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => !target.IsDirty && target.SourcePath == destination && !vm.IsDocumentFileOperationInProgress);
        Assert.False(row.IsDirty);
        Assert.Equal(draft, target.LastSavedText);
        Assert.Equal(draft, await File.ReadAllTextAsync(destination, token));
        Assert.Equal(external, await File.ReadAllTextAsync(files.Script, token));
        Assert.Same(target, vm.SelectedDocument);
    }

    [AvaloniaFact]
    public async Task SaveAllStopsAtAConflictAndExplicitRevertAllowsRetry()
    {
        using var files = new Workspace();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var token = TestContext.Current.CancellationToken;
        var beforePath = Path.Combine(files.Root.FullName, "before.ps1");
        var afterPath = Path.Combine(files.Root.FullName, "after.ps1");
        await UiTestHost.WaitForAsync(() => vm.SelectedRunspace?.ProviderItems.Count > 0);
        await File.WriteAllTextAsync(beforePath, "# before\n", token);
        await File.WriteAllTextAsync(afterPath, "# after\n", token);
        await vm.OpenDocumentFromPathAsync(beforePath, token);
        var before = vm.SelectedDocument!;
        await TypeAsync(shell.Window, before, "# save this");
        await vm.OpenDocumentFromPathAsync(files.Script, token);
        var target = vm.SelectedDocument!;
        await TypeAsync(shell.Window, target, "# conflict draft");
        var draft = target.Text;
        await vm.OpenDocumentFromPathAsync(afterPath, token);
        var after = vm.SelectedDocument!;
        await TypeAsync(shell.Window, after, "# save this on retry");
        const string external = "'keep external'\n";
        await File.WriteAllTextAsync(files.Script, external, token);

        await ClickFileMenuItemAsync(shell.Window, "SaveAllMenuItem");
        await UiTestHost.WaitForAsync(() => vm.StatusText.StartsWith("Save conflict", StringComparison.Ordinal));
        Assert.False(before.IsDirty);
        Assert.Equal(before.Text, await File.ReadAllTextAsync(beforePath, token));
        Assert.True(target.IsDirty);
        Assert.Equal(draft, target.Text);
        Assert.Equal(external, await File.ReadAllTextAsync(files.Script, token));
        Assert.True(after.IsDirty);
        Assert.Equal("# after\n", await File.ReadAllTextAsync(afterPath, token));
        Assert.Same(after, vm.SelectedDocument);

        vm.SelectedDocument = target;
        await ClickFileMenuItemAsync(shell.Window, "RevertFileMenuItem");
        var confirmation = await GetDialogAsync(shell.Window);
        Click(confirmation, confirmation.DiscardChangesButton);
        await UiTestHost.WaitForAsync(() => !target.IsDirty && target.Text == external);
        Assert.Equal(external, target.LastSavedText);
        await TypeAsync(shell.Window, target, "# updated after revert");
        await ClickFileMenuItemAsync(shell.Window, "SaveAllMenuItem");
        await UiTestHost.WaitForAsync(() => vm.StatusText == "Saved 2 documents.");
        Assert.False(target.IsDirty);
        Assert.False(after.IsDirty);
        Assert.Equal(target.Text, await File.ReadAllTextAsync(files.Script, token));
        Assert.Equal(after.Text, await File.ReadAllTextAsync(afterPath, token));
    }

    [AvaloniaFact]
    public async Task DirtyTabAndWindowStayOpenWhenTheFileWasDeletedAfterThePrompt()
    {
        using var files = new Workspace();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        await UiTestHost.WaitForAsync(() => vm.SelectedRunspace?.ProviderItems.Count > 0);
        await vm.OpenDocumentFromPathAsync(files.Script, TestContext.Current.CancellationToken);
        var target = vm.SelectedDocument!;
        await TypeAsync(window, target, "# still here");
        var draft = target.Text;
        var open = vm.Documents.ToArray();

        KeyPress(window, Key.W, PhysicalKey.W, RawInputModifiers.Control);
        var prompt = await GetDialogAsync(window);
        File.Delete(files.Script);
        Click(prompt, prompt.SaveChangesButton);
        await DrainCloseReviewAsync(vm);
        AssertRetained();

        Assert.True(RequestPlatformClose(window));
        prompt = await GetDialogAsync(window);
        Click(prompt, prompt.SaveChangesButton);
        await DrainCloseReviewAsync(vm);
        AssertRetained();

        void AssertRetained()
        {
            Assert.True(window.IsVisible);
            Assert.Empty(window.OwnedWindows);
            Assert.Equal(open, vm.Documents);
            Assert.Same(target, vm.SelectedDocument);
            Assert.True(target.IsDirty);
            Assert.Equal(draft, target.Text);
            Assert.Equal(Workspace.Original, target.LastSavedText);
            Assert.False(File.Exists(files.Script));
            Assert.Contains("is missing. Use Save As", vm.StatusText);
        }
    }

    [AvaloniaFact]
    public async Task DelayedSaveChecksAtTheWriteBoundaryAndPreservesNewerEditsAndCancellation()
    {
        using var files = new Workspace();
        var io = new ControlledFiles();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(io));
        var vm = shell.ViewModel;
        var token = TestContext.Current.CancellationToken;
        await vm.OpenDocumentFromPathAsync(files.Script, token);
        var target = vm.SelectedDocument!;
        await TypeAsync(shell.Window, target, "# draft");
        const string external = "'not safe to overwrite'";

        var gate = PauseWrite();
        var save = vm.SaveSelectedDocumentAsync(token);
        try
        {
            await TypeAsync(shell.Window, target, " with another edit");
            await File.WriteAllTextAsync(files.Script, external, token);
        }
        finally
        {
            gate.SetResult(true);
            await save;
        }
        Assert.Equal(external, await File.ReadAllTextAsync(files.Script, token));
        Assert.Equal(Workspace.Original, target.LastSavedText);
        Assert.True(target.IsDirty);

        await File.WriteAllTextAsync(files.Script, Workspace.Original, token);
        var older = target.Text;
        gate = PauseWrite();
        save = vm.SaveSelectedDocumentAsync(token);
        try
        {
            await TypeAsync(shell.Window, target, " and a later revision");
        }
        finally
        {
            gate.SetResult(true);
            await save;
        }
        var latest = target.Text;
        Assert.NotEqual(older, latest);
        Assert.Equal(older, target.LastSavedText);
        Assert.Equal(older, await File.ReadAllTextAsync(files.Script, token));
        Assert.True(target.IsDirty);

        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token);
        gate = PauseWrite();
        save = vm.SaveSelectedDocumentAsync(cancelled.Token);
        cancelled.Cancel();
        gate.SetResult(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => save);
        Assert.Equal(older, await File.ReadAllTextAsync(files.Script, token));
        Assert.Equal(latest, target.Text);
        Assert.True(target.IsDirty);

        io.BeforeWrite = null;
        await vm.SaveSelectedDocumentAsync(token);
        Assert.Equal(latest, await File.ReadAllTextAsync(files.Script, token));
        Assert.Equal(latest, target.LastSavedText);
        Assert.False(target.IsDirty);

        TaskCompletionSource<bool> PauseWrite()
        {
            var release = Pending<bool>();
            io.BeforeWrite = () => release.Task;
            return release;
        }
    }
}
