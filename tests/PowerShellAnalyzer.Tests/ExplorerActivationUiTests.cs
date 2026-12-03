using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerActivationUiTests
{
    [AvaloniaFact]
    public async Task ExplorerSelectionOpensFilesTogetherAndCopiesPathsWithoutReplacingDirtyTabs()
    {
        using var workspace = new Workspace();
        var binary = Path.Combine(workspace.First, "raw.bin");
        await File.WriteAllBytesAsync(binary, [1, 0, 2], TestContext.Current.CancellationToken);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 960;
        window.Height = 640;
        window.SetSidebarPaneWidth(260);
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(workspace.First);
        await vm.OpenDocumentFromPathAsync(workspace.Alpha, TestContext.Current.CancellationToken);
        var alpha = vm.SelectedDocument!;
        alpha.Text = "'unsaved alpha'";
        vm.FollowActiveFileInExplorer = true;
        var first = FindItem(vm, workspace.Alpha);
        var second = FindItem(vm, workspace.Beta);
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
        await FocusRowAsync(window, first);
        var betaRow = FindRow(tree, second);
        ClickExplorerRow(betaRow, MouseButton.Left, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => tree.SelectedItems.Count == 2);
        Assert.DoesNotContain(vm.Documents, tab => tab.SourcePath == workspace.Beta);
        Assert.Same(alpha, vm.SelectedDocument);

        Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal(string.Join(Environment.NewLine, workspace.Alpha, workspace.Beta), await window.Clipboard!.TryGetTextAsync());
        Press(window, Key.X, PhysicalKey.X, RawInputModifiers.Control);
        Assert.True(vm.HasExplorerCut);
        Assert.Equal("2 items", vm.ExplorerTransferName);
        vm.ClearExplorerTransfer();
        Press(window, Key.F2, PhysicalKey.F2);
        Assert.Empty(window.OwnedWindows);
        ClickExplorerRow(betaRow, MouseButton.Right);
        ContextMenu? menu = null;
        await UiTestHost.WaitForAsync(() => (menu = betaRow.ContextMenu) is { IsOpen: true });
        var menuItems = menu!.ItemsSource!.OfType<MenuItem>().ToArray();
        var expectedMenu = new List<string> { "Open Selected Files (2)" };
        if (vm.CanCompareExplorerFiles) expectedMenu.Add("Compare Selected Files...");
        expectedMenu.AddRange(["Cut Selected Items", "Copy Selected Items", "Copy Items to System Clipboard", "Copy Paths", "Copy Relative Paths",
            "Move Selected Items to Trash...", "Clear Multi-Selection"]);
        Assert.Equal(expectedMenu, menuItems.Select(action => (string?)action.Header));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-multi-selection.png", shell.ContentRoot)));
        ClickExplorerMenuItem(Assert.Single(menuItems, item => Equals(item.Header, "Copy Relative Paths")));
        await UiTestHost.WaitForAsync(() => !menu.IsOpen);
        Assert.Equal(string.Join(Environment.NewLine, "alpha.ps1", "beta.ps1"), await window.Clipboard.TryGetTextAsync());

        ClickExplorerRow(betaRow, MouseButton.Right);
        await UiTestHost.WaitForAsync(() => betaRow.ContextMenu?.IsOpen == true);
        ClickExplorerMenuItem(betaRow.ContextMenu!.ItemsSource!.OfType<MenuItem>().First());
        await UiTestHost.WaitForAsync(() => vm.StatusText == "Opened 2 selected files.");
        Assert.Equal(workspace.Beta, vm.SelectedDocument?.SourcePath);
        Assert.Same(alpha, Assert.Single(vm.Documents, tab => tab.SourcePath == workspace.Alpha));
        Assert.Equal("'unsaved alpha'", alpha.Text);
        Assert.Equal("'alpha on disk'", await File.ReadAllTextAsync(workspace.Alpha, TestContext.Current.CancellationToken));
        Assert.Equal(2, tree.SelectedItems.Count);

        Assert.True(betaRow.Focus(NavigationMethod.Tab));
        Press(window, Key.A, PhysicalKey.A, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => tree.SelectedItems.Count == 3);
        Press(window, Key.Enter, PhysicalKey.Enter);
        try
        {
            await UiTestHost.WaitForAsync(() => vm.StatusText.StartsWith("Opened 2 selected files. Skipped 1.", StringComparison.Ordinal));
        }
        catch (TimeoutException error)
        {
            throw new InvalidOperationException(
                $"Batch open did not report the skipped file. Status: '{vm.StatusText}'. Files: {tree.SelectedItems.Count}. " +
                $"Focus: {window.FocusManager?.GetFocusedElement()?.GetType().Name}. Active file: {vm.SelectedDocument?.Title}.", error);
        }
        Assert.DoesNotContain(vm.Documents, tab => tab.SourcePath == binary);
        Assert.Equal(3, vm.Documents.Count);
        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.Same(second, Assert.Single(tree.SelectedItems));
    }

    [AvaloniaFact]
    public async Task ExplorerComparisonUsesTheRightClickedDraftAndKeepsBothFilesAndTabsIntact()
    {
        if (!WorkspaceTextSearchTests.HasAnchoredFolderSearch) return;
        using var workspace = new Workspace();
        var token = TestContext.Current.CancellationToken;
        const string baseline = "# Relay survey\n$Station = 'North Pier'\n$MinSignal = -65\n$IncludeOffline = $true\n";
        const string saved = "# Relay survey\n$Station = 'North Pier'\n$MinSignal = -60\n$IncludeOffline = $true\n";
        const string revised = "# Relay survey\n$Station = 'Beacon Point'\n$MinSignal = -45\n$IncludeOffline = $false\n";
        await File.WriteAllTextAsync(workspace.Alpha, baseline, token);
        await File.WriteAllTextAsync(workspace.Beta, saved, new System.Text.UnicodeEncoding(false, true), token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        await vm.OpenFolderAsync(workspace.First, token);
        await vm.OpenDocumentFromPathAsync(workspace.Beta, token);
        var draft = vm.SelectedDocument!;
        draft.Text = revised;
        var tabs = vm.Documents.ToArray();
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
        var baseItem = FindItem(vm, workspace.Alpha);
        var currentItem = FindItem(vm, workspace.Beta);
        await FocusRowAsync(window, baseItem);
        var row = FindRow(tree, currentItem);
        ClickExplorerRow(row, MouseButton.Left, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => tree.SelectedItems.Count == 2);

        ClickExplorerRow(row, MouseButton.Right);
        MenuItem? action = null;
        await UiTestHost.WaitForAsync(() => row.ContextMenu is { IsOpen: true } menu &&
            (action = menu.ItemsSource!.OfType<MenuItem>().SingleOrDefault(item => Equals(item.Header, "Compare Selected Files..."))) is { Bounds.Width: > 0 });
        ClickExplorerMenuItem(action!);
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<DocumentDiskComparisonWindow>().Any());
        var dialog = Assert.Single(window.OwnedWindows.OfType<DocumentDiskComparisonWindow>());
        var compare = Assert.IsType<ExplorerFileComparisonViewModel>(dialog.DataContext);
        var rows = dialog.FindControl<ListBox>("ComparisonRows")!;
        await UiTestHost.WaitForAsync(() => rows.SelectedItem is DocumentTextComparison.Line);
        Assert.Equal("Compare Explorer Files", dialog.Title);
        Assert.Equal("Baseline (disk)", compare.BaselineLabel);
        Assert.Equal("Current (unsaved draft)", compare.CurrentLabel);
        Assert.Equal("alpha.ps1", dialog.FindControl<TextBlock>("BaselineFilePath")!.Text);
        Assert.Equal("beta.ps1", dialog.FindControl<TextBlock>("CurrentFilePath")!.Text);
        Assert.Contains("+3 current  /  -3 baseline", compare.Summary);
        Assert.Contains("UTF-16 LE", compare.Summary);
        Assert.Contains(compare.Rows, entry => entry.IsAdded && entry.Text == "$MinSignal = -45");
        Assert.DoesNotContain(compare.Rows, entry => entry.Text == "$MinSignal = -60");
        Assert.False(dialog.FindControl<Button>("ReviewMergeButton")!.IsEffectivelyVisible);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "explorer-file-comparison.png", shell.ContentRoot)));
        dialog.Width = dialog.MinWidth;
        dialog.Height = dialog.MinHeight;
        await UiTestHost.WaitForAsync(() => dialog.ClientSize == new Size(dialog.MinWidth, dialog.MinHeight));
        var baselinePath = dialog.FindControl<TextBlock>("BaselineFilePath")!;
        var currentPath = dialog.FindControl<TextBlock>("CurrentFilePath")!;
        Assert.True(baselinePath.TranslatePoint(new Point(baselinePath.Bounds.Width, 0), dialog)!.Value.X <
            currentPath.TranslatePoint(default, dialog)!.Value.X);
        dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && row.IsKeyboardFocusWithin);
        Assert.Equal(2, tree.SelectedItems.Count);
        Assert.Equal(tabs, vm.Documents);
        Assert.Same(draft, vm.SelectedDocument);
        Assert.True(draft.IsDirty);
        Assert.Equal(revised, draft.Text);
        Assert.Equal(saved, await File.ReadAllTextAsync(workspace.Beta, token));
        Assert.Equal(baseline, await File.ReadAllTextAsync(workspace.Alpha, token));
    }

    [AvaloniaFact]
    public async Task PendingExplorerComparisonDoesNotPublishAfterADraftChangesAndReturns()
    {
        using var workspace = new Workspace();
        var token = TestContext.Current.CancellationToken;
        var fileRead = new GatedComparisonRead();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceTextSearch>(fileRead));
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(workspace.First, token);
        await vm.OpenDocumentFromPathAsync(workspace.Beta, token);
        var draft = vm.SelectedDocument!;
        const string initial = "# Unsaved draft";
        draft.Text = initial;
        using var comparison = Assert.IsType<ExplorerFileComparisonViewModel>(vm.CaptureExplorerComparison(
            FindItem(vm, workspace.Alpha), FindItem(vm, workspace.Beta), () => true));
        var pending = comparison.LoadAsync();
        Assert.Equal(workspace.Alpha, Assert.Single(fileRead.RequestedPaths));
        draft.Text = "# An intervening edit";
        draft.Text = initial;
        fileRead.Result.SetResult(new WorkspaceDocumentText("# Baseline on disk"));
        await pending;
        Assert.Empty(comparison.Rows);
        Assert.Contains("changed. Compare the files again", comparison.Summary);
        Assert.Equal(initial, draft.Text);
    }

    private sealed class GatedComparisonRead : IWorkspaceTextSearch, IWorkspaceFolderSearchRoot
    {
        public List<string> RequestedPaths { get; } = [];
        public TaskCompletionSource<WorkspaceDocumentText?> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IWorkspaceFolderSearchRoot?> CaptureFolderSearchRootAsync(string root, CancellationToken token) =>
            Task.FromResult<IWorkspaceFolderSearchRoot?>(this);

        public Task<WorkspaceDocumentText?> ReadExplicitFileAsync(string path, CancellationToken token)
        {
            RequestedPaths.Add(path);
            return Result.Task.WaitAsync(token);
        }

        public Task<WorkspaceTextSearchResults> FindAsync(string root, string query, bool matchCase,
            IReadOnlyList<WorkspaceTextBuffer> buffers, CancellationToken token, WorkspaceSearchPathFilter? files = null,
            WorkspaceRegexOptions? regex = null) => throw new NotSupportedException();

        public Task<string?> ReadSourceAsync(string root, string path, CancellationToken token) => throw new NotSupportedException();

        Task<WorkspaceFolderTextSource?> IWorkspaceFolderSearchRoot.ReadSourceAsync(string folder, string path, CancellationToken token) =>
            throw new NotSupportedException();

        public void Dispose() { }
    }

    [AvaloniaFact]
    public async Task ExplorerKeyboardRangeDropsHiddenChildrenAndDoesNotOpenFoldersOrFiles()
    {
        using var workspace = new Workspace();
        var branch = Directory.CreateDirectory(Path.Combine(workspace.First, "branch"));
        var child = Path.Combine(branch.FullName, "child.ps1");
        File.WriteAllText(child, "'child'");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        await vm.OpenFolderAsync(workspace.First);
        var folder = FindItem(vm, branch.FullName);
        var alpha = FindItem(vm, workspace.Alpha);
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
        folder.IsExpanded = true;
        await UiTestHost.WaitForAsync(() => folder.ChildrenLoaded && tree.TreeContainerFromItem(folder.Children[0]) is { IsEffectivelyVisible: true });
        var member = Assert.Single(folder.Children);
        await FocusRowAsync(window, folder);
        ClickExplorerRow(FindRow(tree, member), MouseButton.Left, RawInputModifiers.Shift);
        Assert.Equal([folder, member], tree.SelectedItems.OfType<FileExplorerItemViewModel>());
        Press(window, Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Shift);
        Assert.Equal([folder, member, alpha], tree.SelectedItems.OfType<FileExplorerItemViewModel>());
        Assert.Single(vm.Documents);
        folder.IsExpanded = false;
        await UiTestHost.WaitForAsync(() => tree.SelectedItems.Count == 2 && !tree.SelectedItems.Contains(member));
        Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal(string.Join(Environment.NewLine, branch.FullName, workspace.Alpha), await window.Clipboard!.TryGetTextAsync());
        Assert.Single(vm.Documents);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HeldExplorerBatchDoesNotPublishAfterSelectionOrWorkspaceChanges(bool switchWorkspace)
    {
        using var workspace = new Workspace();
        using var files = new GatedRead(workspace.Alpha);
        await using var shell = await LaunchAsync(files);
        var vm = shell.ViewModel;
        var window = shell.Window;
        var original = vm.SelectedDocument;
        await vm.OpenFolderAsync(workspace.First);
        await FocusRowAsync(window, FindItem(vm, workspace.Alpha));
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
        Press(window, Key.A, PhysicalKey.A, RawInputModifiers.Control);
        Assert.Equal(2, tree.SelectedItems.Count);
        Press(window, Key.Enter, PhysicalKey.Enter);
        await files.WaitUntilReadingAsync();
        if (switchWorkspace)
            await vm.OpenFolderAsync(workspace.Second);
        else
            Press(window, Key.Escape, PhysicalKey.Escape);
        files.Release(fail: true);
        await UiTestHost.WaitForAsync(() => !vm.IsOpeningExplorerSelection);
        Assert.Same(original, Assert.Single(vm.Documents));
        Assert.DoesNotContain("Retired read failed", vm.StatusText);
    }

    private static TreeViewItem FindRow(TreeView tree, FileExplorerItemViewModel item) =>
        Assert.IsType<TreeViewItem>(tree.TreeContainerFromItem(item));

    private static void ClickExplorerRow(TreeViewItem row, MouseButton button, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        var target = TopLevel.GetTopLevel(row)!;
        var point = row.TranslatePoint(new Point(40, 10), target)!.Value;
        target.MouseDown(point, button, modifiers);
        target.MouseUp(point, button, modifiers);
    }

    private static void ClickExplorerMenuItem(MenuItem item)
    {
        var target = TopLevel.GetTopLevel(item)!;
        var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), target)!.Value;
        target.MouseDown(point, MouseButton.Left);
        target.MouseUp(point, MouseButton.Left);
    }

    [AvaloniaFact]
    public async Task PreviewFileReusesOneTabAndCanBeKeptByMenuOpenAndEditing()
    {
        using var workspace = new Workspace();
        var gamma = Path.Combine(workspace.First, "gamma.ps1");
        var delta = Path.Combine(workspace.First, "delta.ps1");
        File.WriteAllText(gamma, "# Gamma briefing\n'gamma'");
        File.WriteAllText(delta, "'delta'");
        File.WriteAllText(workspace.Beta, "#region @2 Station Briefing\n[pscustomobject]@{\n    Station = 'North Quay'\n    Status = 'Reviewed'\n    Readings = @(12, 24, 36)\n}\n#endregion\n");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 920;
        window.Height = 660;
        window.SetSidebarPaneWidth(180);
        var vm = shell.ViewModel;
        var original = vm.SelectedDocument;
        await vm.OpenFolderAsync(workspace.First);
        await OpenPreviewAsync(workspace.Alpha, RawInputModifiers.Control);
        var first = vm.SelectedDocument!;
        Assert.Equal(2, vm.Documents.Count);
        Assert.Same(FindItem(vm, workspace.Alpha), Assert.IsType<TreeViewItem>(window.FocusManager!.GetFocusedElement()).DataContext);
        var betaRow = FindItem(vm, workspace.Beta);
        await FocusRowAsync(window, betaRow);
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        var row = Assert.IsType<TreeViewItem>(window.FocusManager!.GetFocusedElement() is TreeViewItem focused ? focused :
            window.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(item => ReferenceEquals(item.DataContext, betaRow)));
        await ClickMenuItemAsync(row, "Preview File");
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument is { IsPreview: true } tab && tab.SourcePath == workspace.Beta);
        var beta = vm.SelectedDocument!;
        Assert.Equal([original, beta], vm.Documents);
        Assert.DoesNotContain(first, vm.Documents);
        TextBlock? title = null;
        await UiTestHost.WaitForAsync(() => (title = window.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(text =>
            text.Name == "DocumentTabTitle" && ReferenceEquals(text.DataContext, beta))) is { Bounds.Width: > 0, IsEffectivelyVisible: true });
        Assert.Equal(Avalonia.Media.FontStyle.Italic, title!.FontStyle);
        Assert.Equal("beta.ps1 (preview)", AutomationProperties.GetName(title));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-preview-tab-920.png", shell.ContentRoot)));
        var tabItem = Assert.IsType<TabItem>(title.FindAncestorOfType<TabItem>());
        Click(title, MouseButton.Right);
        await ClickMenuItemAsync(tabItem, "Keep Open");
        await UiTestHost.WaitForAsync(() => !beta.IsPreview);
        Assert.Same(beta, vm.SelectedDocument);
        Assert.Equal(Avalonia.Media.FontStyle.Normal, title.FontStyle);

        await OpenPreviewAsync(workspace.Alpha, RawInputModifiers.Meta);
        var alpha = vm.SelectedDocument!;
        await FocusRowAsync(window, FindItem(vm, workspace.Alpha));
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !alpha.IsPreview);
        Assert.Same(alpha, vm.SelectedDocument);

        await OpenPreviewAsync(gamma, RawInputModifiers.Control);
        var edited = vm.SelectedDocument!;
        var area = UiTestHost.FindRequiredDescendant<PowerShellAnalyzer.App.Views.DocumentAreaView>(window);
        await UiTestHost.WaitForAsync(area.FocusActiveEditor);
        window.KeyTextInput("# edited preview\n");
        await UiTestHost.WaitForAsync(() => edited.IsDirty && !edited.IsPreview);
        await OpenPreviewAsync(delta, RawInputModifiers.Control);
        Assert.Equal(5, vm.Documents.Count);
        Assert.Same(edited, Assert.Single(vm.Documents, tab => tab.SourcePath == gamma));
        Assert.Contains("# edited preview", edited.Text);
        Assert.Equal("# Gamma briefing\n'gamma'", File.ReadAllText(gamma));
        var last = vm.SelectedDocument!;
        await vm.RunDocumentCommand.ExecuteAsync(null);
        Assert.False(last.IsPreview);
        Assert.Same(last, vm.SelectedDocument);

        await vm.CloseDocumentCommand.ExecuteAsync(last);
        await OpenPreviewAsync(delta, RawInputModifiers.Control);
        var doubleClicked = vm.SelectedDocument!;
        TextBlock? deltaTitle = null;
        await UiTestHost.WaitForAsync(() => (deltaTitle = window.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(text =>
            text.Name == "DocumentTabTitle" && ReferenceEquals(text.DataContext, doubleClicked))) is { Bounds.Width: > 0, IsEffectivelyVisible: true });
        Click(deltaTitle!, MouseButton.Left);
        Click(deltaTitle!, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => !doubleClicked.IsPreview);
        Assert.Same(doubleClicked, vm.SelectedDocument);

        async Task OpenPreviewAsync(string path, RawInputModifiers modifier)
        {
            await FocusRowAsync(window, FindItem(vm, path));
            Press(window, Key.Enter, PhysicalKey.Enter, modifier);
            await UiTestHost.WaitForAsync(() => vm.SelectedDocument is { IsPreview: true } doc && doc.SourcePath == path);
        }

        async Task ClickMenuItemAsync(Control owner, string label)
        {
            MenuItem? entry = null;
            await UiTestHost.WaitForAsync(() => owner.ContextMenu is { IsOpen: true } menu &&
                (entry = (menu.ItemsSource?.OfType<MenuItem>() ?? menu.Items.OfType<MenuItem>())
                    .SingleOrDefault(item => Equals(item.Header, label))) is { Bounds.Width: > 0 });
            Click(entry!, MouseButton.Left);
        }

        static void Click(Control control, MouseButton button)
        {
            var target = TopLevel.GetTopLevel(control)!;
            var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), target)!.Value;
            target.MouseDown(point, button);
            target.MouseUp(point, button);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SlowPreviewCannotTakeFocusAfterAnEditOrANewerExplorerSelection(bool edit)
    {
        using var workspace = new Workspace();
        using var files = new GatedRead(workspace.Alpha);
        await using var shell = await LaunchAsync(files);
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(workspace.First);
        var alpha = FindItem(vm, workspace.Alpha);
        var beta = FindItem(vm, workspace.Beta);
        vm.SelectedFileExplorerItem = alpha;
        var original = vm.SelectedDocument!;
        var preview = vm.PreviewFileExplorerItemAsync(alpha);
        await files.WaitUntilReadingAsync();
        if (edit)
        {
            original.Text = "# keep editing";
        }
        else
        {
            await FocusRowAsync(shell.Window, alpha);
            Press(shell.Window, Key.Down, PhysicalKey.ArrowDown);
            Assert.Same(beta, vm.SelectedFileExplorerItem);
        }
        var status = vm.StatusText;
        files.Release(fail: !edit);
        await preview;
        Assert.Same(original, Assert.Single(vm.Documents));
        Assert.Same(original, vm.SelectedDocument);
        Assert.Equal(status, vm.StatusText);
    }

    [AvaloniaFact]
    public async Task NormalOpenOutranksAPendingPreviewOfTheSameFile()
    {
        using var workspace = new Workspace();
        using var files = new GatedRead(workspace.Alpha);
        await using var shell = await LaunchAsync(files);
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(workspace.First);
        var row = FindItem(vm, workspace.Alpha);
        var pending = vm.PreviewFileExplorerItemAsync(row);
        await files.WaitUntilReadingAsync();
        await vm.ActivateFileExplorerItemAsync(row);
        var opened = vm.SelectedDocument!;
        Assert.False(opened.IsPreview);
        files.Release();
        await pending;
        Assert.Same(opened, Assert.Single(vm.Documents, document => document.SourcePath == workspace.Alpha));
        Assert.Equal("'alpha on disk'", opened.Text);
        Assert.False(opened.IsPreview);
    }

    [AvaloniaFact]
    public async Task AFailedPreviewLeavesTheCurrentPreviewAndItsCaretInPlace()
    {
        using var workspace = new Workspace();
        using var files = new GatedRead(workspace.Alpha);
        await using var shell = await LaunchAsync(files);
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(workspace.First);
        await vm.PreviewFileExplorerItemAsync(FindItem(vm, workspace.Beta));
        var previous = vm.SelectedDocument!;
        previous.CaretOffset = 4;
        var pending = vm.PreviewFileExplorerItemAsync(FindItem(vm, workspace.Alpha));
        await files.WaitUntilReadingAsync();
        files.Release(fail: true);
        await pending;
        Assert.Same(previous, vm.SelectedDocument);
        Assert.Same(previous, Assert.Single(vm.Documents, tab => tab.IsPreview));
        Assert.Equal(4, previous.CaretOffset);
        Assert.Contains("Could not preview alpha.ps1", vm.StatusText);
    }

    [AvaloniaFact]
    public async Task LeftAndRightTraverseExplorerParentsAndChildrenWithoutOpeningFiles()
    {
        using var workspace = new Workspace();
        var branchPath = Directory.CreateDirectory(Path.Combine(workspace.First, "branch")).FullName;
        var nestedPath = Directory.CreateDirectory(Path.Combine(branchPath, "nested")).FullName;
        var script = Path.Combine(nestedPath, "child.ps1");
        File.WriteAllText(script, "'child on disk'");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var scratch = vm.SelectedDocument;
        await vm.OpenFolderAsync(workspace.First);
        var branch = FindItem(vm, branchPath);
        vm.SelectedFileExplorerItem = branch;
        await FocusRowAsync(shell.Window, branch);

        Press(shell.Window, Key.Right, PhysicalKey.ArrowRight);
        await UiTestHost.WaitForAsync(() => branch is { IsExpanded: true, ChildrenLoaded: true });
        await AssertFocusedAsync(branch);

        var nested = Assert.Single(branch.Children);
        Assert.Equal(nestedPath, nested.FullPath);
        Press(shell.Window, Key.Right, PhysicalKey.ArrowRight);
        await AssertFocusedAsync(nested);
        Assert.False(nested.IsExpanded);
        Assert.False(nested.ChildrenLoaded);

        Press(shell.Window, Key.Right, PhysicalKey.ArrowRight);
        await UiTestHost.WaitForAsync(() => nested is { IsExpanded: true, ChildrenLoaded: true });
        var child = Assert.Single(nested.Children);
        Press(shell.Window, Key.Right, PhysicalKey.ArrowRight);
        await AssertFocusedAsync(child);
        Assert.Same(scratch, Assert.Single(vm.Documents));

        Press(shell.Window, Key.Left, PhysicalKey.ArrowLeft);
        await AssertFocusedAsync(nested);
        Assert.True(nested.IsExpanded);
        Press(shell.Window, Key.Left, PhysicalKey.ArrowLeft);
        Assert.False(nested.IsExpanded);
        await AssertFocusedAsync(nested);
        Press(shell.Window, Key.Left, PhysicalKey.ArrowLeft);
        await AssertFocusedAsync(branch);
        Assert.True(branch.IsExpanded);

        async Task AssertFocusedAsync(FileExplorerItemViewModel expected)
        {
            await UiTestHost.WaitForAsync(() => ReferenceEquals(vm.SelectedFileExplorerItem, expected) &&
                shell.Window.FocusManager?.GetFocusedElement() is TreeViewItem row && ReferenceEquals(row.DataContext, expected));
            Assert.Same(scratch, Assert.Single(vm.Documents));
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoadingStatusCannotTakeAnExplorerSelectionOrKeyboardFocus(bool listingFails)
    {
        using var workspace = new Workspace();
        var folder = Directory.CreateDirectory(Path.Combine(workspace.First, "scripts"));
        File.WriteAllText(Path.Combine(folder.FullName, "child.ps1"), "'child on disk'");
        using var files = new GatedRead(workspace.Alpha, folder.FullName);
        await using var shell = await LaunchAsync(files);
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        window.SetSidebarPaneWidth(180);
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(workspace.First);
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
        var branch = FindItem(vm, folder.FullName);
        vm.SelectedFileExplorerItem = branch;
        await FocusRowAsync(window, branch);
        Press(window, Key.Right, PhysicalKey.ArrowRight);
        try
        {
            await files.WaitUntilListingAsync();
            Assert.Equal(FileExplorerLoadState.Loading, branch.LoadState);
            await AssertStatusIsSkippedAsync(listingFails ? null : "explorer-folder-loading.png");
        }
        finally
        {
            files.ReleaseListing(listingFails);
        }
        if (listingFails)
        {
            await UiTestHost.WaitForAsync(() => branch.LoadState == FileExplorerLoadState.Error);
            await AssertStatusIsSkippedAsync("explorer-folder-retry.png");
            Press(window, Key.Left, PhysicalKey.ArrowLeft);
            Assert.False(branch.IsExpanded);
            Press(window, Key.Right, PhysicalKey.ArrowRight);
        }
        await UiTestHost.WaitForAsync(() => branch is { IsExpanded: true, ChildrenLoaded: true });
        var child = Assert.Single(branch.Children);
        await UiTestHost.WaitForAsync(() => Row(child) is { Bounds.Height: > 0 });
        Press(window, Key.Right, PhysicalKey.ArrowRight);
        Assert.Same(child, vm.SelectedFileExplorerItem);
        Assert.Single(vm.Documents);

        TreeViewItem? Row(FileExplorerItemViewModel item) => tree.GetVisualDescendants().OfType<TreeViewItem>()
            .SingleOrDefault(row => ReferenceEquals(row.DataContext, item) && row.IsEffectivelyVisible);

        async Task AssertStatusIsSkippedAsync(string? capture)
        {
            var status = Assert.Single(branch.Children);
            Assert.True(status.IsPlaceholder);
            await UiTestHost.WaitForAsync(() => Row(status) is { Bounds.Height: > 0 });

            Press(window, Key.Right, PhysicalKey.ArrowRight);
            Assert.Same(branch, vm.SelectedFileExplorerItem);
            Assert.Same(branch, Assert.IsType<TreeViewItem>(window.FocusManager!.GetFocusedElement()).DataContext);

            var label = Row(status)!.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == status.Name);
            Assert.False(Assert.Single(label.TextLayout.TextLines).HasCollapsed);
            var point = label.TranslatePoint(new Point(6, label.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Assert.Same(branch, vm.SelectedFileExplorerItem);
            Assert.Same(branch, Assert.IsType<TreeViewItem>(window.FocusManager!.GetFocusedElement()).DataContext);

            Press(window, Key.Down, PhysicalKey.ArrowDown);
            Assert.Same(FindItem(vm, workspace.Alpha), vm.SelectedFileExplorerItem);
            Press(window, Key.Up, PhysicalKey.ArrowUp);
            Assert.Same(branch, vm.SelectedFileExplorerItem);
            Assert.Single(vm.Documents);
            if (capture is not null)
            {
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, capture, shell.ContentRoot)));
            }
        }
    }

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

    private static void Press(Window window, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physicalKey, null);
        window.KeyRelease(key, modifiers, physicalKey, null);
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

    private sealed class GatedRead(string target, string? gatedDirectory = null) : IWorkspaceFileService, IDisposable
    {
        private readonly WorkspaceFileService _inner = new();
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<string> _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _listing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _releaseListing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _readCount;
        private int _gatedListingCount;

        public int ReadCount => Volatile.Read(ref _readCount);

        public Task WaitUntilReadingAsync() =>
            _started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        public Task WaitUntilListingAsync() =>
            _listing.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        public void ReleaseListing(bool fail = false) => _releaseListing.TrySetResult(fail);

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

        public async Task<string?> ReadTextWithinLimitAsync(string filePath, int maxCharacters,
            CancellationToken cancellationToken = default)
        {
            var text = await ReadAllTextAsync(filePath, cancellationToken);
            return text.Length <= maxCharacters ? text : null;
        }

        public async Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string directoryPath, CancellationToken cancellationToken = default)
        {
            if (directoryPath == gatedDirectory && Interlocked.Increment(ref _gatedListingCount) == 1)
            {
                _listing.TrySetResult();
                if (await _releaseListing.Task.WaitAsync(cancellationToken))
                {
                    throw new IOException("Test folder listing could not be read.");
                }
            }
            return await _inner.GetEntriesAsync(directoryPath, cancellationToken);
        }

        public Task WriteAllTextAsync(string filePath, string content, CancellationToken cancellationToken = default) =>
            _inner.WriteAllTextAsync(filePath, content, cancellationToken);

        public Task<WorkspaceFileWriteResult> WriteExistingTextIfUnchangedAsync(string filePath, string expectedText,
            string content, CancellationToken cancellationToken = default) =>
            _inner.WriteExistingTextIfUnchangedAsync(filePath, expectedText, content, cancellationToken);

        public Task CreateNewTextAsync(string filePath, string content, CancellationToken cancellationToken = default) =>
            _inner.CreateNewTextAsync(filePath, content, cancellationToken);

        public void Dispose()
        {
            Release();
            ReleaseListing();
        }
    }
}
