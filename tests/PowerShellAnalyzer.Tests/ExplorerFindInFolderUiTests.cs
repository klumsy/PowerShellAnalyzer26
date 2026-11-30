using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerFindInFolderUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DirectoryMenuFindsOnlyDescendantsAndOpensTheExactMatch(bool pointer)
    {
        var token = TestContext.Current.CancellationToken;
        using var files = new Folders();
        var draftPath = files.Write("scripts/target/match.ps1", "# on disk");
        var nested = files.Write("scripts/target/nested/match.ps1", "# header\r\n# disk needle");
        var sibling = files.Write("scripts/target-neighbor/match.ps1", "# sibling needle");
        files.Write("scripts/match.ps1", "# parent needle");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var host = shell.Window;
        host.Width = host.MinWidth;
        host.Height = host.MinHeight;
        host.SetSidebarPaneWidth(180);
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(draftPath, token);
        var draft = vm.SelectedDocument!;
        draft.Text = "# dirty only needle";
        await vm.OpenDocumentFromPathAsync(sibling, token);
        vm.SelectedDocument!.Text = "# sibling buffer needle";

        var scripts = Assert.Single(vm.FileExplorerItems);
        await vm.ActivateFileExplorerItemAsync(scripts);
        var folder = Path.GetDirectoryName(draftPath)!;
        var row = await WaitForRowAsync(host, folder);
        Assert.False(Assert.IsType<FileExplorerItemViewModel>(row.DataContext).IsExpanded);
        var search = await OpenFolderSearchAsync(host, row, pointer);
        Assert.Equal(folder, Assert.IsType<WorkspaceTextSearchViewModel>(search.DataContext).ScopePath);
        var list = Results(search);
        Submit(search, "needle");
        await UiTestHost.WaitForAsync(() => list.ItemCount == 2 && list.SelectedIndex == 0);
        Assert.Collection(list.Items.Cast<WorkspaceTextMatch>(),
            match => Assert.Equal((draftPath, "match.ps1", "# dirty only needle", true),
                (match.FullPath, match.RelativePath, match.SourceLine, match.FromDraft)),
            match => Assert.Equal((nested, "nested/match.ps1", "# disk needle", false),
                (match.FullPath, match.RelativePath, match.SourceLine, match.FromDraft)));
        Assert.False(Assert.IsType<FileExplorerItemViewModel>(row.DataContext).IsExpanded);
        var capture = await UiTestHost.CaptureAsync(search,
            pointer ? "explorer-find-in-folder-pointer-700.png" : "explorer-find-in-folder-keyboard-700.png", shell.ContentRoot);
        Assert.True(File.Exists(capture));

        if (pointer)
        {
            Click(UiTestHost.FindRequiredDescendant<Button>(search, "WorkspaceSearchOpenButton"), MouseButton.Left);
        }
        else
        {
            Press(search, Key.Down, PhysicalKey.ArrowDown);
            Press(search, Key.Enter, PhysicalKey.Enter);
        }

        var expected = pointer ? draftPath : nested;
        TextEditor? active = null;
        await UiTestHost.WaitForAsync(() => !search.IsVisible && vm.SelectedDocument?.SourcePath == expected &&
            (active = host.GetVisualDescendants().OfType<TextEditor>().SingleOrDefault(editor =>
                editor.IsEffectivelyVisible && editor.TextArea.IsFocused && editor.SelectedText == "needle")) is not null);
        var location = active!.Document.GetLocation(active.SelectionStart);
        Assert.Equal((pointer ? 1 : 2, pointer ? 14 : 8), (location.Line, location.Column));
        Assert.Same(draft, vm.Documents.Single(document => document.SourcePath == draftPath));
        Assert.Equal("# on disk", await File.ReadAllTextAsync(draftPath, token));
    }

    [AvaloniaFact]
    public async Task EscapeAndWorkspaceSwitchCancelFolderSearchAndDropLateResults()
    {
        var token = TestContext.Current.CancellationToken;
        using var files = new Folders();
        using var replacement = new Folders();
        var file = files.Write("target/match.ps1", "# needle");
        var folder = Path.GetDirectoryName(file)!;
        var service = new GatedSearch(file);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceTextSearch>(service));
        var host = shell.Window;
        var vm = shell.ViewModel;
        var original = vm.SelectedDocument;
        await vm.OpenFolderAsync(files.Root, token);
        var row = await WaitForRowAsync(host, folder);
        var first = await OpenFolderSearchAsync(host, row);
        Submit(first, "needle");
        var canceled = Assert.Single(service.Scans);
        Assert.Equal((files.Root, folder), (canceled.Root, canceled.Folder));
        Press(first, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !first.IsVisible && canceled.Token.IsCancellationRequested && row.IsFocused);

        var second = await OpenFolderSearchAsync(host, row);
        Submit(second, "needle");
        var retired = service.Scans[1];
        await vm.OpenFolderAsync(replacement.Root, token);
        await UiTestHost.WaitForAsync(() => !second.IsVisible && retired.Token.IsCancellationRequested);
        canceled.Complete();
        retired.Complete();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Empty(service.Reads);
        Assert.Same(original, Assert.Single(vm.Documents));
        Assert.DoesNotContain(host.OwnedWindows, window => window.IsVisible && window.Title == "Find in Folder");
        Assert.Empty(Assert.IsType<WorkspaceTextSearchViewModel>(second.DataContext).Matches);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingMatchReadCannotSelectAfterFolderRowReplacementOrWorkspaceSwitch(bool swapWorkspace)
    {
        var token = TestContext.Current.CancellationToken;
        using var files = new Folders();
        using var replacement = new Folders();
        var file = files.Write("target/match.ps1", "# needle");
        var folder = Path.GetDirectoryName(file)!;
        var service = new GatedSearch(file);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceTextSearch>(service));
        var host = shell.Window;
        var vm = shell.ViewModel;
        var original = vm.SelectedDocument;
        await vm.OpenFolderAsync(files.Root, token);
        var originalItem = Assert.Single(vm.FileExplorerItems);
        var search = await OpenFolderSearchAsync(host, await WaitForRowAsync(host, folder));
        Submit(search, "needle");
        Assert.Single(service.Scans).Complete();
        await UiTestHost.WaitForAsync(() => Results(search).ItemCount == 1);
        Press(search, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => service.Reads.Count == 1);
        var read = Assert.Single(service.Reads);
        Assert.Equal((files.Root, file), (read.Root, read.Path));

        if (swapWorkspace)
        {
            await vm.OpenFolderAsync(replacement.Root, token);
        }
        else
        {
            Directory.Delete(folder, recursive: true);
            await vm.RefreshFileExplorerCommand.ExecuteAsync(null);
            Assert.Empty(vm.FileExplorerItems);
            files.Write("target/match.ps1", "# needle");
            await vm.RefreshFileExplorerCommand.ExecuteAsync(null);
            Assert.NotSame(originalItem, Assert.Single(vm.FileExplorerItems));
        }

        await UiTestHost.WaitForAsync(() => !search.IsVisible && read.Token.IsCancellationRequested);
        read.Completion.SetResult("# needle");
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Same(original, Assert.Single(vm.Documents));
        Assert.Same(original, vm.SelectedDocument);
    }

    [AvaloniaFact]
    public async Task OpenBufferCannotBypassPathValidationWhenItsFileBecomesALink()
    {
        if (OperatingSystem.IsWindows()) return;

        var token = TestContext.Current.CancellationToken;
        using var files = new Folders();
        using var outside = new Folders();
        var file = files.Write("target/match.ps1", "# disk");
        var external = outside.Write("match.ps1", "# needle");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var original = vm.SelectedDocument;
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(file, token);
        vm.SelectedDocument!.Text = "# needle";
        vm.SelectedDocument = original;

        var host = shell.Window;
        var search = await OpenFolderSearchAsync(host, await WaitForRowAsync(host, Path.GetDirectoryName(file)!));
        Submit(search, "needle");
        await UiTestHost.WaitForAsync(() => Results(search).SelectedItem is WorkspaceTextMatch { FromDraft: true });
        File.Delete(file);
        File.CreateSymbolicLink(file, external);
        Press(search, Key.Enter, PhysicalKey.Enter);
        var status = UiTestHost.FindRequiredDescendant<TextBlock>(search, "WorkspaceSearchStatus");
        await UiTestHost.WaitForAsync(() => status.Text?.StartsWith("That line changed", StringComparison.Ordinal) == true);
        Assert.True(search.IsVisible);
        Assert.Same(original, vm.SelectedDocument);
    }

    private static async Task<TreeViewItem> WaitForRowAsync(Window host, string folder)
    {
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(host, "SidebarExplorerTree");
        TreeViewItem? row = null;
        await UiTestHost.WaitForAsync(() => (row = tree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(item =>
            item.DataContext is FileExplorerItemViewModel entry && entry.FullPath == folder &&
            item.IsEffectivelyVisible && item.Bounds.Height > 0)) is not null);
        return row!;
    }

    private static async Task<Window> OpenFolderSearchAsync(Window host, TreeViewItem row, bool pointer = false)
    {
        if (pointer)
        {
            var header = row.GetVisualDescendants().OfType<Grid>().Single(grid =>
                grid.Name == "PART_Header" && ReferenceEquals(grid.TemplatedParent, row));
            Click(header, MouseButton.Right);
        }
        else
        {
            Assert.True(row.Focus(NavigationMethod.Directional));
            Press(host, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        }

        MenuItem? action = null;
        await UiTestHost.WaitForAsync(() => row.ContextMenu is { IsOpen: true } menu &&
            (action = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Find in Folder..."))).Bounds.Width > 0);
        if (pointer)
        {
            Click(action!, MouseButton.Left);
        }
        else
        {
            var root = TopLevel.GetTopLevel(action!)!;
            var enabled = row.ContextMenu!.Items.OfType<MenuItem>().Where(item => item.IsEffectivelyEnabled).ToArray();
            Press(root, Key.Home, PhysicalKey.Home);
            for (var index = 0; index < Array.IndexOf(enabled, action); index++) Press(root, Key.Down, PhysicalKey.ArrowDown);
            Assert.True(action!.IsFocused);
            Press(root, Key.Enter, PhysicalKey.Enter);
        }

        Window? search = null;
        await UiTestHost.WaitForAsync(() => (search = host.OwnedWindows.SingleOrDefault(window => window.Title == "Find in Folder"))?.IsVisible == true &&
            UiTestHost.FindRequiredDescendant<TextBox>(search, "WorkspaceSearchQuery").IsKeyboardFocusWithin);
        return search!;
    }

    private static ListBox Results(Window search) => UiTestHost.FindRequiredDescendant<ListBox>(search, "WorkspaceSearchResults");

    private static void Submit(Window search, string query)
    {
        search.KeyTextInput(query);
        Press(search, Key.Enter, PhysicalKey.Enter);
    }

    private static void Press(TopLevel root, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None)
    {
        root.KeyPress(key, mods, physical, null);
        if (root.IsVisible) root.KeyRelease(key, mods, physical, null);
    }

    private static void Click(Control control, MouseButton button)
    {
        var root = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        root.MouseDown(point, button);
        root.MouseUp(point, button);
    }

    private sealed class Folders : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-find-folder-");
        public string Root => _directory.FullName;

        public string Write(string relative, string text)
        {
            var path = Path.Combine(Root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }

        public void Dispose() => _directory.Delete(recursive: true);
    }

    private sealed class GatedSearch(string file) : IWorkspaceTextSearch
    {
        public List<Scan> Scans { get; } = [];
        public List<Read> Reads { get; } = [];

        public Task<WorkspaceTextSearchResults> FindAsync(string root, string query, bool matchCase,
            IReadOnlyList<WorkspaceTextBuffer> openBuffers, CancellationToken cancellationToken, string? folder = null)
        {
            var scan = new Scan(root, folder, cancellationToken, file);
            Scans.Add(scan);
            return scan.Completion.Task;
        }

        public Task<string?> ReadSourceAsync(string root, string filePath, CancellationToken cancellationToken)
        {
            var read = new Read(root, filePath, cancellationToken);
            Reads.Add(read);
            return read.Completion.Task;
        }

        public sealed record Scan(string Root, string? Folder, CancellationToken Token, string Path)
        {
            public TaskCompletionSource<WorkspaceTextSearchResults> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public void Complete() => Completion.SetResult(new(
                [new(Path, "match.ps1", 1, 3, "# needle", "# ", "needle", "", false)], false, false, 0));
        }

        public sealed record Read(string Root, string Path, CancellationToken Token)
        {
            public TaskCompletionSource<string?> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
