using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerActivationUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OlderOpenCannotPublishAfterOpeningADifferentExplorerFile(bool oldReadFails)
    {
        using var workspace = new Workspace();
        using var files = new GatedRead(workspace.Alpha);
        await using var shell = await LaunchAsync(files);
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(workspace.First);
        var alpha = FindItem(vm, workspace.Alpha);
        var beta = FindItem(vm, workspace.Beta);

        var old = vm.ActivateFileExplorerItemAsync(alpha);
        await files.WaitUntilReadingAsync();
        await FocusRowAsync(shell.Window, beta);
        Press(shell.Window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.SourcePath == workspace.Beta);
        var active = vm.SelectedDocument;
        var statuses = TrackStatuses(vm);

        files.Release(oldReadFails);
        await old;
        Assert.Same(active, vm.SelectedDocument);
        Assert.DoesNotContain(statuses, status => status.Contains(Path.GetFileName(workspace.Alpha), StringComparison.Ordinal));
        Assert.DoesNotContain(vm.Documents, document => document.SourcePath == workspace.Alpha);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetiredWorkspaceOpenCannotPublishATabOrError(bool oldReadFails)
    {
        using var workspace = new Workspace();
        using var files = new GatedRead(workspace.Alpha);
        await using var shell = await LaunchAsync(files);
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(workspace.First);
        var active = vm.SelectedDocument;
        var old = vm.ActivateFileExplorerItemAsync(FindItem(vm, workspace.Alpha));
        await files.WaitUntilReadingAsync();

        await vm.OpenFolderAsync(workspace.Second);
        var statuses = TrackStatuses(vm);
        files.Release(oldReadFails);
        await old;

        Assert.Equal(workspace.Second, vm.WorkspaceFolderPath);
        Assert.Same(active, vm.SelectedDocument);
        Assert.DoesNotContain(statuses, status => status.Contains(Path.GetFileName(workspace.Alpha), StringComparison.Ordinal));
        Assert.Same(active, Assert.Single(vm.Documents));
    }

    private static List<string> TrackStatuses(MainWindowViewModel vm)
    {
        var statuses = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.StatusText))
            {
                statuses.Add(vm.StatusText);
            }
        };
        return statuses;
    }

    [AvaloniaFact]
    public async Task ReopeningTheSameRowSharesItsReadAndArrowSelectionDoesNotSupersedeIt()
    {
        using var workspace = new Workspace();
        using var files = new GatedRead(workspace.Alpha);
        await using var shell = await LaunchAsync(files);
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(workspace.First);
        var scratch = vm.SelectedDocument;
        var alpha = FindItem(vm, workspace.Alpha);
        var beta = FindItem(vm, workspace.Beta);
        vm.SelectedFileExplorerItem = alpha;
        await FocusRowAsync(shell.Window, alpha);

        var first = vm.ActivateFileExplorerItemAsync(alpha);
        await files.WaitUntilReadingAsync();
        var second = vm.ActivateFileExplorerItemAsync(alpha);
        Press(shell.Window, Key.Down, PhysicalKey.ArrowDown);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(vm.SelectedFileExplorerItem, beta));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Same(scratch, Assert.Single(vm.Documents));
        Assert.Equal(1, files.ReadCount);
        Assert.False(second.IsCompleted);

        files.Release();
        await Task.WhenAll(first, second);
        var opened = Assert.Single(vm.Documents, document => document.SourcePath == workspace.Alpha);
        Assert.Same(opened, vm.SelectedDocument);
        Assert.Same(beta, vm.SelectedFileExplorerItem);
        Assert.False(opened.IsDirty);

        opened.Text = "'unsaved draft'";
        vm.SelectedDocument = scratch;
        await vm.ActivateFileExplorerItemAsync(alpha);
        Assert.Same(opened, vm.SelectedDocument);
        Assert.Equal("'unsaved draft'", opened.Text);
        Assert.True(opened.IsDirty);
        Assert.Equal(1, files.ReadCount);
    }

    [AvaloniaFact]
    public async Task LateReadDoesNotReplaceADraftOpenedWhileItWasPending()
    {
        using var workspace = new Workspace();
        using var files = new GatedRead(workspace.Alpha);
        await using var shell = await LaunchAsync(files);
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(workspace.First);
        var pending = vm.ActivateFileExplorerItemAsync(FindItem(vm, workspace.Alpha));
        await files.WaitUntilReadingAsync();

        await vm.OpenDocumentFromPathAsync(workspace.Alpha, TestContext.Current.CancellationToken);
        var draft = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
        draft.Text = "'already edited'";
        files.Release();
        await pending;

        Assert.Same(draft, vm.SelectedDocument);
        Assert.Same(draft, Assert.Single(vm.Documents, document => document.SourcePath == workspace.Alpha));
        Assert.True(draft.IsDirty);
        Assert.Equal("'already edited'", draft.Text);
    }

    [AvaloniaFact]
    public async Task SamePathReplacementDoesNotReviveARetiredExplorerOpen()
    {
        using var workspace = new Workspace();
        using var files = new GatedRead(workspace.Alpha);
        await using var shell = await LaunchAsync(files);
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(workspace.First);
        var alpha = FindItem(vm, workspace.Alpha);
        var pending = vm.ActivateFileExplorerItemAsync(alpha);
        await files.WaitUntilReadingAsync();

        File.Delete(workspace.Alpha);
        await vm.RefreshFileExplorerCommand.ExecuteAsync(null);
        File.WriteAllText(workspace.Alpha, "'replacement'");
        await vm.RefreshFileExplorerCommand.ExecuteAsync(null);
        var replacement = FindItem(vm, workspace.Alpha);
        Assert.NotSame(alpha, replacement);
        var status = vm.StatusText;
        files.Release();
        await pending;
        Assert.Equal(status, vm.StatusText);
        Assert.Single(vm.Documents);

        await vm.ActivateFileExplorerItemAsync(replacement);
        Assert.Equal("'replacement'", vm.SelectedDocument?.Text);
    }

    private static Task<UiShellHandle> LaunchAsync(GatedRead files) =>
        UiTestHost.LaunchMainWindowAsync(configureServices: services => services.AddSingleton<IWorkspaceFileService>(files));

    private static FileExplorerItemViewModel FindItem(MainWindowViewModel model, string path) =>
        Assert.Single(model.FileExplorerItems, item => item.FullPath == path);

    private static async Task FocusRowAsync(Window window, FileExplorerItemViewModel item)
    {
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
        TreeViewItem? Row() => tree.GetVisualDescendants().OfType<TreeViewItem>()
            .FirstOrDefault(row => ReferenceEquals(row.DataContext, item) && row.IsEffectivelyVisible);
        await UiTestHost.WaitForAsync(() => Row() is not null);
        Assert.True(Row()!.Focus(NavigationMethod.Directional));
    }

    private static void Press(Window window, Key key, PhysicalKey physicalKey)
    {
        window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
        window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
    }

    private sealed class Workspace : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("psa-explorer-activation-");

        public Workspace()
        {
            First = _root.CreateSubdirectory("first").FullName;
            Second = _root.CreateSubdirectory("second").FullName;
            Alpha = Path.Combine(First, "alpha.ps1");
            Beta = Path.Combine(First, "beta.ps1");
            File.WriteAllText(Alpha, "'alpha on disk'");
            File.WriteAllText(Beta, "'beta on disk'");
            File.WriteAllText(Path.Combine(Second, "alpha.ps1"), "'other workspace'");
        }

        public string First { get; }
        public string Second { get; }
        public string Alpha { get; }
        public string Beta { get; }

        public void Dispose() => _root.Delete(recursive: true);
    }

    private sealed class GatedRead(string target) : IWorkspaceFileService, IDisposable
    {
        private readonly WorkspaceFileService _inner = new();
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<string> _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _readCount;

        public int ReadCount => Volatile.Read(ref _readCount);

        public Task WaitUntilReadingAsync() =>
            _started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        public void Release(bool fail = false)
        {
            if (fail)
            {
                _release.TrySetException(new IOException("Retired read failed."));
            }
            else
            {
                _release.TrySetResult("'captured alpha'");
            }
        }

        public Task<string> ReadAllTextAsync(string filePath, CancellationToken cancellationToken = default)
        {
            if (filePath == target && Interlocked.Increment(ref _readCount) == 1)
            {
                _started.TrySetResult();
                return _release.Task;
            }

            return _inner.ReadAllTextAsync(filePath, cancellationToken);
        }

        public Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string directoryPath, CancellationToken cancellationToken = default) =>
            _inner.GetEntriesAsync(directoryPath, cancellationToken);

        public Task WriteAllTextAsync(string filePath, string content, CancellationToken cancellationToken = default) =>
            _inner.WriteAllTextAsync(filePath, content, cancellationToken);

        public Task<WorkspaceFileWriteResult> WriteExistingTextIfUnchangedAsync(string filePath, string expectedText,
            string content, CancellationToken cancellationToken = default) =>
            _inner.WriteExistingTextIfUnchangedAsync(filePath, expectedText, content, cancellationToken);

        public Task CreateNewTextAsync(string filePath, string content, CancellationToken cancellationToken = default) =>
            _inner.CreateNewTextAsync(filePath, content, cancellationToken);

        public void Dispose() => Release();
    }
}
