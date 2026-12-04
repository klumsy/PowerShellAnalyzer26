using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspacePickerUiTests
{
    [AvaloniaFact]
    public async Task ExplorerButtonToolbarMenuAndShortcutShareTheFolderPicker()
    {
        using var fixture = new FolderFixture();
        var picker = new RecordingPicker();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
        var window = shell.Window;
        var vm = shell.ViewModel;
        var openFolder = UiTestHost.FindRequiredDescendant<Button>(window, "ExplorerOpenFolderButton");
        var toolbar = window.FindControl<Button>("OpenFolderToolbarButton")!;
        var fileMenu = window.FindControl<MenuItem>("FileMenu")!;
        var menuOpenFolder = window.FindControl<MenuItem>("OpenFolderMenuItem")!;
        var starter = vm.WorkspaceFolderPath;
        var cancelled = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        picker.FolderReplies.Enqueue(() => cancelled.Task);

        await ClickAsync(window, openFolder);
        await UiTestHost.WaitForAsync(() => picker.Calls.Count == 1);
        await ClickAsync(window, toolbar);
        Assert.Equal(new[] { "folder" }, picker.Calls.ToArray());
        cancelled.SetResult(null);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Equal(starter, vm.WorkspaceFolderPath);

        vm.IsFileExplorerVisible = false;
        picker.EnqueueFolder(fixture.Empty.FullName);
        await KeyAsync(window, Key.O, PhysicalKey.O, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => vm.WorkspaceFolderPath == fixture.Empty.FullName && openFolder.IsEffectivelyVisible);
        Assert.True(vm.IsFileExplorerVisible);
        Assert.Empty(vm.FileExplorerItems);

        picker.FolderReplies.Enqueue(() => Task.FromException<string?>(new IOException("picker failed")));
        Assert.True(openFolder.Focus());
        await KeyAsync(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => vm.StatusText.Contains("File picker unavailable", StringComparison.Ordinal));
        Assert.Equal(fixture.Empty.FullName, vm.WorkspaceFolderPath);

        picker.EnqueueFolder(fixture.Filled.FullName);
        await ClickAsync(window, toolbar);
        await UiTestHost.WaitForAsync(() => vm.WorkspaceFolderPath == fixture.Filled.FullName && !openFolder.IsEffectivelyVisible);
        Assert.Equal(fixture.ScriptPath, Assert.Single(vm.FileExplorerItems).FullPath);

        picker.EnqueueFolder(fixture.Empty.FullName);
        await ClickAsync(window, fileMenu);
        await UiTestHost.WaitForAsync(() => fileMenu.IsSubMenuOpen && menuOpenFolder.IsEffectivelyVisible &&
            menuOpenFolder.Bounds.Width > 0);
        await ClickAsync(Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(menuOpenFolder)), menuOpenFolder);
        await UiTestHost.WaitForAsync(() => vm.WorkspaceFolderPath == fixture.Empty.FullName);
        Assert.Equal(5, picker.Calls.Count);
        Assert.All(picker.Calls, call => Assert.Equal("folder", call));
    }

    [AvaloniaFact]
    public async Task FileShortcutAndDelayedSavePickerOperateOnTheExpectedDocument()
    {
        using var fixture = new FolderFixture();
        var picker = new RecordingPicker();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
        var vm = shell.ViewModel;
        var window = shell.Window;
        var token = TestContext.Current.CancellationToken;
        picker.FileReplies.Enqueue(() => Task.FromResult<string?>(fixture.ScriptPath));
        await KeyAsync(window, Key.O, PhysicalKey.O, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.SourcePath == fixture.ScriptPath);
        Assert.Equal(new[] { "file" }, picker.Calls.ToArray());

        vm.NewDocumentCommand.Execute(null);
        var original = vm.SelectedDocument!;
        original.Text = "'original draft'";
        var saveReply = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        picker.SaveReplies.Enqueue(() => saveReply.Task);
        await KeyAsync(window, Key.S, PhysicalKey.S, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => picker.Calls.Count == 2);
        Assert.Equal($"save:{original.Title}", picker.Calls[1]);
        Assert.Equal(fixture.Filled.FullName, Assert.Single(picker.StartFolders[1]));

        vm.NewDocumentCommand.Execute(null);
        var other = vm.SelectedDocument!;
        other.Text = "'other draft'";
        var savedPath = Path.Combine(fixture.Empty.FullName, "saved.ps1");
        saveReply.SetResult(savedPath);
        await UiTestHost.WaitForAsync(() => original.SourcePath == savedPath);
        Assert.Same(other, vm.SelectedDocument);
        Assert.Null(other.SourcePath);
        Assert.True(other.IsDirty);
        Assert.Equal("'original draft'", await File.ReadAllTextAsync(savedPath, token));

        vm.SelectedDocument = original;
        original.Text = "'updated'";
        await KeyAsync(window, Key.S, PhysicalKey.S, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => !original.IsDirty);
        Assert.Equal("'updated'", await File.ReadAllTextAsync(savedPath, token));
        Assert.Equal(2, picker.Calls.Count);
    }

    [AvaloniaFact]
    public async Task FileAndFolderPickersSuggestTheRightDirectoryWithoutChangingTheWorkspaceOnCancel()
    {
        using var fixture = new FolderFixture();
        var picker = new RecordingPicker();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
        var vm = shell.ViewModel;
        await vm.OpenDocumentFromPathAsync(fixture.ScriptPath);
        var document = vm.SelectedDocument!;
        await vm.OpenFolderAsync(fixture.Empty.FullName);
        vm.SelectedDocument = document;

        await CheckAsync(Key.S, PhysicalKey.S, RawInputModifiers.Control | RawInputModifiers.Shift,
            [fixture.Filled.FullName, fixture.Empty.FullName]);
        await CheckAsync(Key.O, PhysicalKey.O, RawInputModifiers.Control,
            [fixture.Filled.FullName, fixture.Empty.FullName]);
        await CheckAsync(Key.O, PhysicalKey.O, RawInputModifiers.Control | RawInputModifiers.Shift,
            [fixture.Empty.FullName, fixture.Filled.FullName]);
        Assert.Same(document, vm.SelectedDocument);
        Assert.Equal(fixture.ScriptPath, document.SourcePath);

        vm.NewDocumentCommand.Execute(null);
        var draft = vm.SelectedDocument!;
        draft.Text = "'untitled draft'";
        await CheckAsync(Key.S, PhysicalKey.S, RawInputModifiers.Control,
            [fixture.Empty.FullName, fixture.Filled.FullName]);
        Assert.Null(draft.SourcePath);
        Assert.True(draft.IsDirty);
        Assert.Same(draft, vm.SelectedDocument);
        Assert.Equal(fixture.Empty.FullName, vm.WorkspaceFolderPath);

        async Task CheckAsync(Key key, PhysicalKey physical, RawInputModifiers modifiers, string[] folders)
        {
            var previous = picker.Calls.Count;
            await KeyAsync(shell.Window, key, physical, modifiers);
            await UiTestHost.WaitForAsync(() => picker.Calls.Count == previous + 1);
            Assert.Equal(folders, picker.StartFolders[previous]);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        }
    }

    [AvaloniaFact]
    public async Task ToolbarAndShortcutRunOnlyTheirNamedTargetAndPreserveOtherDrafts()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var scriptButton = window.FindControl<Button>("RunScriptToolbarButton")!;
        var commandButton = window.FindControl<Button>("RunCommandToolbarButton")!;
        var doc = shell.ViewModel.SelectedDocument!;
        var runspace = shell.ViewModel.SelectedRunspace!;
        doc.Text = "'script-only'";
        runspace.CommandText = "'command-only'";

        await ClickAsync(window, scriptButton);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.OfType<string>().Contains("script-only"));
        Assert.Equal("'command-only'", runspace.CommandText);
        Assert.DoesNotContain("command-only", runspace.ResultRows);

        await ClickAsync(window, commandButton);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.OfType<string>().Contains("command-only"));
        Assert.DoesNotContain("script-only", runspace.ResultRows);
        Assert.Empty(runspace.CommandText);

        doc.Text = "'keyboard-script'";
        runspace.CommandText = "'another command draft'";
        await KeyAsync(window, Key.F5, PhysicalKey.F5, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.OfType<string>().Contains("keyboard-script"));
        Assert.Equal("'another command draft'", runspace.CommandText);
    }

    private static Task ClickAsync(TopLevel window, Control control) => Dispatcher.UIThread.InvokeAsync(() =>
    {
        var center = new Point(control.Bounds.Width / 2, control.Bounds.Height / 2);
        var point = control.TranslatePoint(center, window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }).GetTask();

    private static Task KeyAsync(Window window, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None) =>
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.KeyPress(key, modifiers, physicalKey, null);
            window.KeyRelease(key, modifiers, physicalKey, null);
        }).GetTask();

    private sealed class RecordingPicker : IWorkspacePathPicker
    {
        public List<string> Calls { get; } = [];
        public List<IReadOnlyList<string>> StartFolders { get; } = [];
        public Queue<Func<Task<string?>>> FolderReplies { get; } = new();
        public Queue<Func<Task<string?>>> FileReplies { get; } = new();
        public Queue<Func<Task<string?>>> SaveReplies { get; } = new();

        public void EnqueueFolder(string path) => FolderReplies.Enqueue(() => Task.FromResult<string?>(path));

        public Task<string?> PickFolderAsync(Window owner) => Record("folder", FolderReplies);
        public Task<string?> PickFolderAsync(Window owner, IReadOnlyList<string> startFolders) => Record("folder", FolderReplies, startFolders);
        public Task<string?> PickFileAsync(Window owner) => Record("file", FileReplies);
        public Task<string?> PickFileAsync(Window owner, IReadOnlyList<string> startFolders) => Record("file", FileReplies, startFolders);
        public Task<string?> PickSavePathAsync(Window owner, string suggestedName) => Record($"save:{suggestedName}", SaveReplies);
        public Task<string?> PickSavePathAsync(Window owner, string suggestedName, IReadOnlyList<string> startFolders) =>
            Record($"save:{suggestedName}", SaveReplies, startFolders);

        private Task<string?> Record(string name, Queue<Func<Task<string?>>> replies, IReadOnlyList<string>? startFolders = null)
        {
            Calls.Add(name);
            StartFolders.Add(startFolders ?? []);
            return replies.TryDequeue(out var reply) ? reply() : Task.FromResult<string?>(null);
        }
    }

    private sealed class FolderFixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("psa-picker-");

        public FolderFixture()
        {
            Empty = _root.CreateSubdirectory("empty");
            Filled = _root.CreateSubdirectory("filled");
            ScriptPath = Path.Combine(Filled.FullName, "workspace.ps1");
            File.WriteAllText(ScriptPath, "'hello'");
        }

        public DirectoryInfo Empty { get; }
        public DirectoryInfo Filled { get; }
        public string ScriptPath { get; }

        public void Dispose() => _root.Delete(recursive: true);
    }
}
