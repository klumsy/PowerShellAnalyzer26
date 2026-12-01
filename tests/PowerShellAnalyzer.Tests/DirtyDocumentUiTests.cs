using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed partial class DirtyDocumentUiTests
{
    [AvaloniaFact]
    public async Task ViewModelWithoutDialogCannotDiscardEdits()
    {
        using var files = new Workspace();
        var io = new ControlledFiles();
        var root = TestPaths.FindRepoRoot();
        await using var services = new ServiceCollection()
            .AddPowerShellAnalyzerApplication()
            .AddPowerShellAnalyzerInfrastructure(root)
            .AddPowerShellAnalyzerPowerShell()
            .AddSingleton<IWorkspaceFileService>(io)
            .BuildServiceProvider();
        await using var vm = ActivatorUtilities.CreateInstance<MainWindowViewModel>(services, files.Root.FullName);
        var document = new DocumentTabViewModel("document.ps1", Workspace.Original, files.Script);
        vm.Documents.Add(document);
        vm.SelectedDocument = document;
        document.Text = "# preserve these edits";

        await vm.CloseSelectedDocumentCommand.ExecuteAsync(null);
        await vm.RevertSelectedDocumentCommand.ExecuteAsync(null);

        Assert.Same(document, Assert.Single(vm.Documents));
        Assert.Equal("# preserve these edits", document.Text);
        Assert.True(document.IsDirty);
        Assert.Null(io.RequestedReadPath);
    }

    [AvaloniaFact]
    public async Task TabCloseButtonPromptsForItsInactiveTabAndDiscardClearsExplorerMarker()
    {
        using var files = new Workspace();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(files.Root.FullName);
        await vm.OpenDocumentFromPathAsync(files.Script);
        var target = vm.SelectedDocument!;
        await TypeAsync(shell.Window, target, "# unsaved");
        var row = Assert.Single(vm.FileExplorerItems);
        Assert.True(row.IsDirty);
        var other = NewDocument(vm);
        await TypeAsync(shell.Window, other, "# keep me");

        Click(shell.Window, TabCloseButton(shell.Window, target));
        var dialog = await GetDialogAsync(shell.Window);
        Assert.Equal(target.Title, dialog.FindControl<TextBlock>("DocumentName")!.Text);
        Assert.Equal(files.Script, dialog.FindControl<TextBlock>("DocumentPath")!.Text);
        var cancel = dialog.FindControl<Button>("CancelChangesButton")!;
        await UiTestHost.WaitForAsync(() => cancel.IsFocused);
        KeyPress(dialog, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !vm.CloseDocumentCommand.IsRunning);
        Assert.Contains(target, vm.Documents);
        Assert.Contains("unsaved", target.Text);
        Assert.Same(other, vm.SelectedDocument);

        Click(shell.Window, TabCloseButton(shell.Window, target));
        dialog = await GetDialogAsync(shell.Window);
        Click(dialog, dialog.FindControl<Button>("DiscardChangesButton")!);
        await UiTestHost.WaitForAsync(() => !vm.Documents.Contains(target));
        Assert.Same(other, vm.SelectedDocument);
        Assert.Equal("# keep me", other.Text);
        Assert.False(row.IsDirty);
        Assert.Equal(Workspace.Original, File.ReadAllText(files.Script));
    }

    [AvaloniaFact]
    public async Task FileMenuCloseSavesTheCapturedFileEvenWhenSelectionChangesDuringPrompt()
    {
        using var files = new Workspace();
        var reply = Pending<UnsavedDocumentChoice>();
        var dialog = new RecordingDialog { CloseReply = () => reply.Task };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(workspaceDocumentDialog: dialog);
        var vm = shell.ViewModel;
        await vm.OpenDocumentFromPathAsync(files.Script);
        var target = vm.SelectedDocument!;
        await TypeAsync(shell.Window, target, "# save this");
        var savedText = target.Text;

        await ClickFileMenuItemAsync(shell.Window, "CloseFileMenuItem");
        Assert.Equal((target.Title, files.Script), Assert.Single(dialog.CloseRequests));
        var other = NewDocument(vm);
        await TypeAsync(shell.Window, other, "# do not save");
        reply.SetResult(UnsavedDocumentChoice.Save);

        await UiTestHost.WaitForAsync(() => !vm.CloseSelectedDocumentCommand.IsRunning);
        Assert.DoesNotContain(target, vm.Documents);
        Assert.Same(other, vm.SelectedDocument);
        Assert.True(other.IsDirty);
        Assert.Equal(savedText, File.ReadAllText(files.Script));
    }

    [AvaloniaFact]
    public async Task DiscardDoesNotApplyToEditsMadeWhileConfirmationIsPending()
    {
        var reply = Pending<UnsavedDocumentChoice>();
        var dialog = new RecordingDialog { CloseReply = () => reply.Task };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(workspaceDocumentDialog: dialog);
        var vm = shell.ViewModel;
        var target = NewDocument(vm);
        await TypeAsync(shell.Window, target, "# first");

        KeyPress(shell.Window, Key.W, PhysicalKey.W, RawInputModifiers.Control);
        Assert.Single(dialog.CloseRequests);
        await TypeAsync(shell.Window, target, " and new");
        reply.SetResult(UnsavedDocumentChoice.Discard);

        await UiTestHost.WaitForAsync(() => !vm.CloseSelectedDocumentCommand.IsRunning);
        Assert.Contains(target, vm.Documents);
        Assert.True(target.IsDirty);
        Assert.Equal("# first and new", target.Text);
    }

    [AvaloniaFact]
    public async Task CloseShortcutKeepsUntitledOnSaveAsCancellationAndSavesLatestBufferOnRetry()
    {
        using var files = new Workspace();
        var pick = Pending<string?>();
        var picker = new SavePicker { Reply = () => pick.Task };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
        var vm = shell.ViewModel;
        var target = NewDocument(vm);
        await TypeAsync(shell.Window, target, "# draft");

        KeyPress(shell.Window, Key.W, PhysicalKey.W, RawInputModifiers.Control);
        var confirmation = await GetDialogAsync(shell.Window);
        Assert.False(confirmation.FindControl<TextBlock>("DocumentPath")!.IsVisible);
        Click(confirmation, confirmation.FindControl<Button>("SaveChangesButton")!);
        Assert.Equal(target.Title, Assert.Single(picker.SuggestedNames));
        await TypeAsync(shell.Window, target, " edited");
        var other = NewDocument(vm);
        await TypeAsync(shell.Window, other, "# separate draft");
        pick.SetResult(null);
        await UiTestHost.WaitForAsync(() => !vm.CloseSelectedDocumentCommand.IsRunning);
        Assert.Contains(target, vm.Documents);
        Assert.Null(target.SourcePath);
        Assert.True(target.IsDirty);
        Assert.Equal("# draft edited", target.Text);
        Assert.Same(other, vm.SelectedDocument);

        var destination = Path.Combine(files.Root.FullName, "saved.ps1");
        picker.Reply = () => Task.FromResult<string?>(destination);
        vm.SelectedDocument = target;
        await TypeAsync(shell.Window, target, " again");
        KeyPress(shell.Window, Key.W, PhysicalKey.W, RawInputModifiers.Control);
        confirmation = await GetDialogAsync(shell.Window);
        Click(confirmation, confirmation.FindControl<Button>("SaveChangesButton")!);
        await UiTestHost.WaitForAsync(() => !vm.Documents.Contains(target));
        Assert.Equal(2, picker.SuggestedNames.Count);
        Assert.Equal("# draft edited again", File.ReadAllText(destination));
        Assert.Equal("# separate draft", other.Text);
        Assert.True(other.IsDirty);
    }

    [AvaloniaFact]
    public async Task ContextCloseOtherFilesKeepsItsClickedTabAndStopsOnCancel()
    {
        var choices = new Queue<UnsavedDocumentChoice>([UnsavedDocumentChoice.Discard, UnsavedDocumentChoice.Cancel]);
        var dialog = new RecordingDialog { CloseReply = () => Task.FromResult(choices.Dequeue()) };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(workspaceDocumentDialog: dialog);
        var vm = shell.ViewModel;
        var keep = vm.SelectedDocument!;
        await TypeAsync(shell.Window, keep, "# keep");
        var keptText = keep.Text;
        var first = NewDocument(vm);
        await TypeAsync(shell.Window, first, "# discard");
        var second = NewDocument(vm);
        await TypeAsync(shell.Window, second, "# cancel");

        var header = shell.Window.GetVisualDescendants().OfType<TextBlock>()
            .Single(text => text.Name == "DocumentTabTitle" && ReferenceEquals(text.DataContext, keep));
        var tab = header.FindAncestorOfType<TabItem>()!;
        Click(shell.Window, header, MouseButton.Right);
        await UiTestHost.WaitForAsync(() => tab.ContextMenu is { IsOpen: true } menu &&
            menu.Items.OfType<MenuItem>().Any(item => item.Bounds.Width > 0));
        var closeOthers = tab.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Close Other Files"));
        Click(TopLevel.GetTopLevel(closeOthers)!, closeOthers);

        await UiTestHost.WaitForAsync(() => dialog.CloseRequests.Count == 2);
        Assert.Equal(new[] { first.Title, second.Title }, dialog.CloseRequests.Select(request => request.Title));
        Assert.Equal(new[] { keep, second }, vm.Documents);
        Assert.Equal("# cancel", second.Text);
        Assert.Equal(keptText, keep.Text);
        Assert.True(keep.IsDirty);
    }

    [AvaloniaFact]
    public async Task F9CannotChangeSourceBreakpointsWhileReloadReadsTheFile()
    {
        using var files = new Workspace();
        var token = TestContext.Current.CancellationToken;
        var io = new ControlledFiles();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(io));
        var vm = shell.ViewModel;
        var runspace = vm.SelectedRunspace!;
        await vm.OpenDocumentFromPathAsync(files.Script, token);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
        Assert.True(editor.TextArea.Focus());
        KeyPress(shell.Window, Key.F9, PhysicalKey.F9);
        await UiTestHost.WaitForAsync(() => runspace.Breakpoints.Count == 1 && !vm.ToggleBreakpointCommand.IsRunning);
        var original = Assert.Single(runspace.Breakpoints);

        var read = Pending<string>();
        io.Read = () => read.Task;
        var reload = vm.RevertSelectedDocumentCommand.ExecuteAsync(null);
        try
        {
            Assert.False(vm.ToggleBreakpointCommand.CanExecute(null));
            KeyPress(shell.Window, Key.F9, PhysicalKey.F9);
            Assert.False(vm.ToggleBreakpointCommand.IsRunning);
            Assert.Same(original, Assert.Single(runspace.Breakpoints));
        }
        finally
        {
            const string updated = "# added externally\n" + Workspace.Original;
            await File.WriteAllTextAsync(files.Script, updated, token);
            read.SetResult(updated);
            await reload;
        }

        Assert.Equal(2, original.Line);
        Assert.True(vm.ToggleBreakpointCommand.CanExecute(null));
        await UiTestHost.WaitForAsync(() => editor.Text == vm.SelectedDocument!.Text);
        editor.CaretOffset = editor.Document.GetLineByNumber(2).Offset;
        KeyPress(shell.Window, Key.F9, PhysicalKey.F9);
        await UiTestHost.WaitForAsync(() => runspace.Breakpoints.Count == 0);
    }

    [AvaloniaFact]
    public async Task RevertMenuConfirmsDiscardAndRejectsAStaleRead()
    {
        using var files = new Workspace();
        var io = new ControlledFiles();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(io));
        var vm = shell.ViewModel;
        await UiTestHost.WaitForAsync(() => vm.SelectedRunspace?.ProviderItems.Count > 0);
        Assert.False(vm.RevertSelectedDocumentCommand.CanExecute(null));
        await vm.OpenDocumentFromPathAsync(files.Script);
        var target = vm.SelectedDocument!;
        await TypeAsync(shell.Window, target, "# local");
        var localText = target.Text;

        await ClickFileMenuItemAsync(shell.Window, "RevertFileMenuItem");
        var dialog = await GetDialogAsync(shell.Window);
        Assert.Equal("Revert File", dialog.Title);
        Assert.False(dialog.FindControl<Button>("SaveChangesButton")!.IsVisible);
        KeyPress(dialog, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !vm.RevertSelectedDocumentCommand.IsRunning);
        Assert.Equal(localText, target.Text);
        Assert.True(target.IsDirty);

        var read = Pending<string>();
        io.Read = () => read.Task;
        await ConfirmRevertAsync();
        Assert.Equal(files.Script, io.RequestedReadPath);
        await TypeAsync(shell.Window, target, " newer");
        var newerText = target.Text;
        var other = NewDocument(vm);
        await TypeAsync(shell.Window, other, "# other");
        read.SetResult(Workspace.Original);
        await UiTestHost.WaitForAsync(() => vm.StatusText.StartsWith("Did not revert", StringComparison.Ordinal));
        Assert.Equal(newerText, target.Text);
        Assert.True(target.IsDirty);
        Assert.Same(other, vm.SelectedDocument);

        io.Read = () => Task.FromException<string>(new FileNotFoundException("File moved."));
        vm.SelectedDocument = target;
        await ConfirmRevertAsync();
        await UiTestHost.WaitForAsync(() => vm.StatusText.StartsWith("Could not revert", StringComparison.Ordinal));
        Assert.Equal(newerText, target.Text);
        Assert.True(target.IsDirty);

        io.Read = null;
        await ConfirmRevertAsync();
        await UiTestHost.WaitForAsync(() => target.Text == Workspace.Original && !target.IsDirty);
        Assert.Equal("# other", other.Text);
        Assert.Equal(Workspace.Original, UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window).Text);

        async Task ConfirmRevertAsync()
        {
            await ClickFileMenuItemAsync(shell.Window, "RevertFileMenuItem");
            var confirmation = await GetDialogAsync(shell.Window);
            Click(confirmation, confirmation.FindControl<Button>("DiscardChangesButton")!);
        }
    }

    [AvaloniaFact]
    public async Task CloseSaveFailureAndEditsDuringWriteKeepDocumentOpen()
    {
        using var files = new Workspace();
        var io = new ControlledFiles { BeforeWrite = () => Task.FromException(new IOException("Write failed.")) };
        var dialog = new RecordingDialog { CloseReply = () => Task.FromResult(UnsavedDocumentChoice.Save) };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(workspaceDocumentDialog: dialog,
            configureServices: services => services.AddSingleton<IWorkspaceFileService>(io));
        var vm = shell.ViewModel;
        await UiTestHost.WaitForAsync(() => vm.SelectedRunspace?.ProviderItems.Count > 0);
        await vm.OpenDocumentFromPathAsync(files.Script);
        var target = vm.SelectedDocument!;
        await TypeAsync(shell.Window, target, "# local");
        var firstEdit = target.Text;

        KeyPress(shell.Window, Key.W, PhysicalKey.W, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => vm.StatusText.StartsWith("Could not save", StringComparison.Ordinal));
        Assert.True(target.IsDirty);
        Assert.Equal(firstEdit, target.Text);
        Assert.Equal(Workspace.Original, File.ReadAllText(files.Script));

        var write = Pending<bool>();
        io.BeforeWrite = () => write.Task;
        KeyPress(shell.Window, Key.W, PhysicalKey.W, RawInputModifiers.Control);
        Assert.True(vm.CloseSelectedDocumentCommand.IsRunning);
        await TypeAsync(shell.Window, target, " newer");
        var newerText = target.Text;
        write.SetResult(true);
        await UiTestHost.WaitForAsync(() => !vm.CloseSelectedDocumentCommand.IsRunning);
        Assert.Equal(firstEdit, File.ReadAllText(files.Script));
        Assert.Contains(target, vm.Documents);
        Assert.True(target.IsDirty);
        Assert.Equal(newerText, target.Text);
        Assert.Contains("newer edits", vm.StatusText);
    }

    private static TaskCompletionSource<T> Pending<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static DocumentTabViewModel NewDocument(MainWindowViewModel vm)
    {
        vm.NewDocumentCommand.Execute(null);
        return vm.SelectedDocument!;
    }

    private static async Task TypeAsync(Window window, DocumentTabViewModel document, string text)
    {
        DocumentEditorView? editor = null;
        await UiTestHost.WaitForAsync(() => (editor = window.GetVisualDescendants().OfType<DocumentEditorView>()
            .FirstOrDefault(view => view.IsEffectivelyVisible && ReferenceEquals(view.DataContext, document))) is not null);
        Assert.True(editor!.FocusEditor());
        var actual = editor.GetVisualDescendants().OfType<TextEditor>().Single();
        actual.CaretOffset = actual.Text.Length;
        var expected = document.Text + text;
        window.KeyTextInput(text);
        Assert.Equal(expected, document.Text);
    }

    private static Button TabCloseButton(Window window, DocumentTabViewModel document) =>
        window.GetVisualDescendants().OfType<Button>().Single(button =>
            button.Name == "DocumentCloseButton" && ReferenceEquals(button.DataContext, document));

    private static async Task<DocumentConfirmationWindow> GetDialogAsync(Window window)
    {
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<DocumentConfirmationWindow>()
            .Any(dialog => dialog.IsVisible && dialog.Bounds.Height > 0));
        return Assert.Single(window.OwnedWindows.OfType<DocumentConfirmationWindow>());
    }

    private static async Task ClickFileMenuItemAsync(Window window, string name)
    {
        var file = window.FindControl<MenuItem>("FileMenu")!;
        var item = window.FindControl<MenuItem>(name)!;
        Click(window, file);
        await UiTestHost.WaitForAsync(() => file.IsSubMenuOpen && item.IsEffectivelyVisible && item.Bounds.Width > 0);
        Click(TopLevel.GetTopLevel(item)!, item);
    }

    private static void Click(TopLevel root, Control control, MouseButton button = MouseButton.Left)
    {
        var center = new Point(control.Bounds.Width / 2, control.Bounds.Height / 2);
        var position = control.TranslatePoint(center, root)!.Value;
        root.MouseDown(position, button);
        root.MouseUp(position, button);
    }

    private static void KeyPress(Window window, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physicalKey, null);
        if (window.IsVisible)
        {
            window.KeyRelease(key, modifiers, physicalKey, null);
        }
    }

    private sealed class Workspace : IDisposable
    {
        public const string Original = "'disk'\n";
        public DirectoryInfo Root { get; } = Directory.CreateTempSubdirectory("psa-dirty-docs-");
        public string Script { get; }

        public Workspace()
        {
            Script = Path.Combine(Root.FullName, "document.ps1");
            File.WriteAllText(Script, Original);
        }

        public void Dispose() => Root.Delete(recursive: true);
    }

    private sealed class RecordingDialog : IWorkspaceDocumentDialog
    {
        public List<(string Title, string? Path)> CloseRequests { get; } = [];
        public required Func<Task<UnsavedDocumentChoice>> CloseReply { get; init; }

        public Task<UnsavedDocumentChoice> ConfirmCloseAsync(Window owner, string title, string? path)
        {
            CloseRequests.Add((title, path));
            return CloseReply();
        }

        public Task<bool> ConfirmRevertAsync(Window owner, string title, string path) => Task.FromResult(false);
    }

    private sealed class SavePicker : IWorkspacePathPicker
    {
        public List<string> SuggestedNames { get; } = [];
        public required Func<Task<string?>> Reply { get; set; }

        public Task<string?> PickSavePathAsync(Window owner, string suggestedName)
        {
            SuggestedNames.Add(suggestedName);
            return Reply();
        }

        public Task<string?> PickFolderAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickFileAsync(Window owner) => Task.FromResult<string?>(null);
    }

    private sealed class ControlledFiles : IWorkspaceFileService
    {
        private readonly WorkspaceFileService _inner = new();
        public Func<Task<string>>? Read { get; set; }
        public Func<string, int, CancellationToken, Task<string?>>? ReadBounded { get; set; }
        public Func<Task>? BeforeWrite { get; set; }
        public string? RequestedReadPath { get; private set; }

        public Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string directoryPath, CancellationToken cancellationToken = default) =>
            _inner.GetEntriesAsync(directoryPath, cancellationToken);

        public Task<string> ReadAllTextAsync(string filePath, CancellationToken cancellationToken = default)
        {
            RequestedReadPath = filePath;
            return Read?.Invoke() ?? _inner.ReadAllTextAsync(filePath, cancellationToken);
        }

        public Task<string?> ReadTextWithinLimitAsync(string filePath, int maxCharacters, CancellationToken cancellationToken = default) =>
            ReadBounded?.Invoke(filePath, maxCharacters, cancellationToken) ??
            _inner.ReadTextWithinLimitAsync(filePath, maxCharacters, cancellationToken);

        public async Task WriteAllTextAsync(string filePath, string content, CancellationToken cancellationToken = default)
        {
            if (BeforeWrite is { } beforeWrite)
            {
                await beforeWrite();
            }

            await _inner.WriteAllTextAsync(filePath, content, cancellationToken);
        }

        public async Task CreateNewTextAsync(string filePath, string content, CancellationToken cancellationToken = default)
        {
            if (BeforeWrite is { } beforeWrite)
            {
                await beforeWrite();
            }

            await _inner.CreateNewTextAsync(filePath, content, cancellationToken);
        }

        public async Task<WorkspaceFileWriteResult> WriteExistingTextIfUnchangedAsync(string filePath, string expectedText, string content,
            CancellationToken cancellationToken = default)
        {
            if (BeforeWrite is { } beforeWrite)
            {
                await beforeWrite();
            }

            return await _inner.WriteExistingTextIfUnchangedAsync(filePath, expectedText, content, cancellationToken);
        }
    }
}
