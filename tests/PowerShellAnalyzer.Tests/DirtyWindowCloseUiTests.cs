using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Abstractions;

namespace PowerShellAnalyzer.Tests;

public sealed partial class DirtyDocumentUiTests
{
    [AvaloniaFact]
    public async Task CleanWindowClosesImmediatelyThroughThePlatformCallback()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var closed = 0;
        shell.Window.Closed += (_, _) => closed++;

        Assert.False(RequestPlatformClose(shell.Window));
        Assert.Equal(1, closed);
        Assert.False(shell.Window.IsVisible);
        Assert.Empty(shell.Window.OwnedWindows);
    }

    [AvaloniaFact]
    public async Task WindowCloseReviewsAllTabsBeforeSavingAndCancellationClosesNone()
    {
        using var files = new Workspace();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        await vm.OpenDocumentFromPathAsync(files.Script);
        var saved = vm.SelectedDocument!;
        await TypeAsync(shell.Window, saved, "# save this");
        var draft = NewDocument(vm);
        await TypeAsync(shell.Window, draft, "# discard this");
        var open = vm.Documents.ToArray();

        Assert.True(RequestPlatformClose(shell.Window));
        var first = await GetDialogAsync(shell.Window);
        Assert.Equal(saved.Title, first.DocumentName.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(first, "unsaved-window-close.png", shell.ContentRoot)));
        Assert.True(RequestPlatformClose(shell.Window));
        Assert.Same(first, Assert.Single(shell.Window.OwnedWindows));
        Click(first, first.SaveChangesButton);
        var second = await GetDialogAsync(shell.Window);
        Assert.Equal(draft.Title, second.DocumentName.Text);
        Assert.Equal(Workspace.Original, File.ReadAllText(files.Script));
        Assert.Equal(open, vm.Documents);
        KeyPress(second, Key.Escape, PhysicalKey.Escape);
        await DrainCloseReviewAsync(vm);

        Assert.True(shell.Window.IsVisible);
        Assert.Equal(open, vm.Documents);
        Assert.True(saved.IsDirty);
        Assert.True(draft.IsDirty);
        Assert.Same(draft, vm.SelectedDocument);
        Assert.Equal(Workspace.Original, File.ReadAllText(files.Script));

        Assert.True(RequestPlatformClose(shell.Window));
        first = await GetDialogAsync(shell.Window);
        Click(first, first.SaveChangesButton);
        second = await GetDialogAsync(shell.Window);
        Click(second, second.DiscardChangesButton);
        await UiTestHost.WaitForAsync(() => !shell.Window.IsVisible);
        Assert.Equal(saved.Text, File.ReadAllText(files.Script));
        Assert.Equal(open, vm.Documents);
        Assert.False(saved.IsDirty);
        Assert.Equal("# discard this", draft.Text);
    }

    [AvaloniaFact]
    public async Task WindowCloseKeepsDraftWhenPickerIsAbandonedOrDestinationAppearsBeforeWrite()
    {
        using var files = new Workspace();
        var destination = Path.Combine(files.Root.FullName, "picked.ps1");
        var pick = Pending<string?>();
        var write = Pending<bool>();
        var writeStarted = false;
        var picker = new SavePicker { Reply = () => pick.Task };
        var io = new ControlledFiles { BeforeWrite = () => { writeStarted = true; return write.Task; } };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker,
            configureServices: services => services.AddSingleton<IWorkspaceFileService>(io));
        var vm = shell.ViewModel;
        var draft = NewDocument(vm);
        await TypeAsync(shell.Window, draft, "# unsaved draft");

        await ChooseSaveAsync();
        Assert.Equal(draft.Title, Assert.Single(picker.SuggestedNames));
        pick.SetResult(null);
        await DrainCloseReviewAsync(vm);
        Assert.True(shell.Window.IsVisible);
        Assert.True(draft.IsDirty);
        Assert.False(writeStarted);

        picker.Reply = () => Task.FromResult<string?>(destination);
        await ChooseSaveAsync();
        await UiTestHost.WaitForAsync(() => writeStarted);
        File.WriteAllText(destination, "unrelated contents");
        write.SetResult(true);
        await DrainCloseReviewAsync(vm);
        Assert.True(shell.Window.IsVisible);
        Assert.Null(draft.SourcePath);
        Assert.True(draft.IsDirty);
        Assert.Equal("# unsaved draft", draft.Text);
        Assert.Equal("unrelated contents", File.ReadAllText(destination));
        Assert.StartsWith("Could not save", vm.StatusText);

        var unused = Path.Combine(files.Root.FullName, "new.ps1");
        picker.Reply = () => Task.FromResult<string?>(unused);
        await ChooseSaveAsync();
        await UiTestHost.WaitForAsync(() => !shell.Window.IsVisible);
        Assert.Equal(draft.Text, File.ReadAllText(unused));

        async Task ChooseSaveAsync()
        {
            Assert.True(RequestPlatformClose(shell.Window));
            var prompt = await GetDialogAsync(shell.Window);
            Click(prompt, prompt.SaveChangesButton);
        }
    }

    [AvaloniaFact]
    public async Task WindowCloseKeepsNewerEditsWhilePickerIsOpen()
    {
        using var files = new Workspace();
        var destination = Path.Combine(files.Root.FullName, "picked.ps1");
        var pick = Pending<string?>();
        var picker = new SavePicker { Reply = () => pick.Task };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
        var vm = shell.ViewModel;
        var draft = NewDocument(vm);
        await TypeAsync(shell.Window, draft, "# draft");

        Assert.True(RequestPlatformClose(shell.Window));
        var prompt = await GetDialogAsync(shell.Window);
        Click(prompt, prompt.SaveChangesButton);
        Assert.Single(picker.SuggestedNames);
        await TypeAsync(shell.Window, draft, " newer");
        pick.SetResult(destination);
        await DrainCloseReviewAsync(vm);

        Assert.True(shell.Window.IsVisible);
        Assert.Equal("# draft newer", draft.Text);
        Assert.True(draft.IsDirty);
        Assert.False(File.Exists(destination));
    }

    [AvaloniaFact]
    public async Task WindowCloseRejectsAStaleDiscardAndHonorsAnIndependentClosingVeto()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var first = vm.SelectedDocument!;
        var second = NewDocument(vm);
        first.Text = "# first draft";
        second.Text = "# second draft";

        Assert.True(RequestPlatformClose(shell.Window));
        var prompt = await GetDialogAsync(shell.Window);
        Click(prompt, prompt.DiscardChangesButton);
        prompt = await GetDialogAsync(shell.Window);
        first.Text += " with newer edits";
        Click(prompt, prompt.DiscardChangesButton);
        await DrainCloseReviewAsync(vm);
        Assert.True(shell.Window.IsVisible);
        Assert.Equal("# first draft with newer edits", first.Text);
        Assert.Equal(new[] { first, second }, vm.Documents);

        var retries = 0;
        shell.Window.Closing += VetoProgrammaticClose;
        await DiscardBothAsync();
        await DrainCloseReviewAsync(vm);
        Assert.Equal(1, retries);
        Assert.True(shell.Window.IsVisible);
        Assert.Equal(new[] { first, second }, vm.Documents);

        shell.Window.Closing -= VetoProgrammaticClose;
        await DiscardBothAsync();
        await UiTestHost.WaitForAsync(() => !shell.Window.IsVisible);

        async Task DiscardBothAsync()
        {
            Assert.True(RequestPlatformClose(shell.Window));
            var dialog = await GetDialogAsync(shell.Window);
            Click(dialog, dialog.DiscardChangesButton);
            dialog = await GetDialogAsync(shell.Window);
            Click(dialog, dialog.DiscardChangesButton);
        }

        void VetoProgrammaticClose(object? sender, WindowClosingEventArgs args)
        {
            if (args.IsProgrammatic)
            {
                retries++;
                args.Cancel = true;
            }
        }
    }

    [AvaloniaFact]
    public async Task WindowCloseKeepsDiscardedTabsWhenAnotherSaveFailsOrReceivesNewerEdits()
    {
        using var files = new Workspace();
        var io = new ControlledFiles { BeforeWrite = () => Task.FromException(new IOException("Write failed.")) };
        var answers = new Queue<UnsavedDocumentChoice>();
        var dialog = new RecordingDialog { CloseReply = () => Task.FromResult(answers.Dequeue()) };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(workspaceDocumentDialog: dialog,
            configureServices: services => services.AddSingleton<IWorkspaceFileService>(io));
        var vm = shell.ViewModel;
        var discarded = vm.SelectedDocument!;
        await TypeAsync(shell.Window, discarded, "# keep unless close succeeds");
        await vm.OpenDocumentFromPathAsync(files.Script);
        var saved = vm.SelectedDocument!;
        await TypeAsync(shell.Window, saved, "# to save");
        var savedSnapshot = saved.Text;
        var open = vm.Documents.ToArray();

        RequestClose();
        await UiTestHost.WaitForAsync(() => vm.StatusText.StartsWith("Could not save", StringComparison.Ordinal));
        await DrainCloseReviewAsync(vm);
        Assert.True(shell.Window.IsVisible);
        Assert.Equal(open, vm.Documents);
        Assert.True(discarded.IsDirty);
        Assert.True(saved.IsDirty);
        Assert.Equal(Workspace.Original, File.ReadAllText(files.Script));

        var write = Pending<bool>();
        var writeStarted = false;
        io.BeforeWrite = () => { writeStarted = true; return write.Task; };
        RequestClose();
        await UiTestHost.WaitForAsync(() => writeStarted);
        await TypeAsync(shell.Window, saved, " and newer");
        write.SetResult(true);
        await DrainCloseReviewAsync(vm);

        Assert.True(shell.Window.IsVisible);
        Assert.Equal(open, vm.Documents);
        Assert.True(discarded.IsDirty);
        Assert.True(saved.IsDirty);
        Assert.Equal(savedSnapshot + " and newer", saved.Text);
        Assert.Equal(savedSnapshot, File.ReadAllText(files.Script));

        void RequestClose()
        {
            answers.Enqueue(UnsavedDocumentChoice.Discard);
            answers.Enqueue(UnsavedDocumentChoice.Save);
            Assert.True(RequestPlatformClose(shell.Window));
        }
    }

    [AvaloniaFact]
    public async Task FileExitHonorsDirtyDraftReviewAndRetriesAnOrdinaryQuit()
    {
        using var desktop = new ClassicDesktopStyleApplicationLifetime();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(desktopLifetime: desktop);
        var quitVetoes = new List<bool>();
        desktop.ShutdownRequested += (_, args) =>
        {
            // The harness has no running desktop lifetime. Deliver its window callback
            // without letting the lifetime shut down the test dispatcher.
            quitVetoes.Add(RequestPlatformClose(shell.Window, WindowCloseReason.ApplicationShutdown));
            args.Cancel = true;
        };
        var draft = shell.ViewModel.SelectedDocument!;
        await TypeAsync(shell.Window, draft, "# unsaved");

        Assert.True(RequestPlatformClose(shell.Window, WindowCloseReason.OSShutdown));
        await DrainCloseReviewAsync(shell.ViewModel);
        Assert.Empty(shell.Window.OwnedWindows);
        Assert.Empty(quitVetoes);

        await ClickFileMenuItemAsync(shell.Window, "ExitApplicationMenuItem");
        var prompt = await GetDialogAsync(shell.Window);
        Click(prompt, prompt.CancelChangesButton);
        await DrainCloseReviewAsync(shell.ViewModel);
        Assert.True(Assert.Single(quitVetoes));
        Assert.True(shell.Window.IsVisible);

        await ClickFileMenuItemAsync(shell.Window, "ExitApplicationMenuItem");
        prompt = await GetDialogAsync(shell.Window);
        Click(prompt, prompt.DiscardChangesButton);
        await UiTestHost.WaitForAsync(() => !shell.Window.IsVisible);
        Assert.Equal(new[] { true, true, false }, quitVetoes);
    }

    private static async Task DrainCloseReviewAsync(MainWindowViewModel vm)
    {
        await UiTestHost.WaitForAsync(() => !vm.IsDocumentFileOperationInProgress);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    }

    private static bool RequestPlatformClose(Window window, WindowCloseReason reason = WindowCloseReason.WindowClosing)
    {
        // Headless exposes this callback on its concrete platform implementation, not via its input helpers.
        var platform = window.PlatformImpl!;
        var closing = (Func<WindowCloseReason, bool>)platform.GetType().GetProperty("Closing")!.GetValue(platform)!;
        return closing(reason);
    }
}
