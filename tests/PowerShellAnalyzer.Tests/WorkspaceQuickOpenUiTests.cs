using Avalonia;
using Avalonia.Automation;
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

public sealed class WorkspaceQuickOpenUiTests
{
    [AvaloniaTheory]
    [InlineData(800, false)]
    [InlineData(1440, true)]
    public async Task SearchUsesOneCompactDialogAndOpensTheIntendedDuplicate(int width, bool keyboard)
    {
        using var fixture = new Workspaces();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var token = TestContext.Current.CancellationToken;
        window.Width = width;
        var initial = vm.SelectedDocument!;
        var explorer = UiTestHost.FindRequiredDescendant<Button>(window, "ExplorerQuickOpenButton");
        var menuItem = window.FindControl<MenuItem>("WorkspaceQuickOpenMenuItem")!;
        Assert.False(explorer.IsEnabled);
        Assert.False(menuItem.IsEnabled);
        await vm.OpenFolderAsync(fixture.First.FullName, token);
        Assert.True(menuItem.IsEnabled);
        var scripts = Assert.Single(vm.FileExplorerItems, item => item.Name == "scripts");
        vm.SelectedFileExplorerItem = scripts;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        var command = UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox");
        var target = keyboard ? fixture.Release : fixture.Dev;
        if (keyboard)
        {
            await vm.OpenDocumentFromPathAsync(target, token);
            vm.SelectedDocument!.Text = "# unsaved release draft";
            vm.SelectedDocument = initial;
        }

        await UiTestHost.WaitForAsync(() => explorer.IsEnabled && explorer.Bounds.Width >= 20);
        var refresh = UiTestHost.FindRequiredDescendant<Button>(window, "ExplorerRefreshButton");
        var explorerTop = explorer.TranslatePoint(default, window)!.Value;
        var refreshTop = refresh.TranslatePoint(default, window)!.Value;
        Assert.Equal(explorerTop.Y, refreshTop.Y);
        Assert.InRange(explorer.Bounds.Height, 20, 30);
        Assert.True(explorerTop.X + explorer.Bounds.Width <= refreshTop.X);
        Assert.True(editor.TextArea.Focus());
        if (keyboard)
        {
            KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Control);
        }
        else
        {
            await UiTestHost.CaptureAsync(window, "workspace-quick-open-explorer-800.png", shell.ContentRoot);
            Click(window, explorer);
        }

        var dialog = await GetDialogAsync(window);
        var query = dialog.FindControl<TextBox>("QuickOpenQuery")!;
        var results = dialog.FindControl<ListBox>("QuickOpenResults")!;
        var open = dialog.FindControl<Button>("QuickOpenButton")!;
        var model = Assert.IsType<WorkspaceQuickOpenViewModel>(dialog.DataContext);
        Assert.Equal(width, window.ClientSize.Width);
        Assert.InRange(dialog.ClientSize.Width, 380, 560);
        Assert.InRange(dialog.ClientSize.Height, 260, 360);
        var scopeLabel = dialog.FindControl<TextBlock>("QuickOpenWorkspaceName")!;
        Assert.Equal("automation-workspace", scopeLabel.Text);
        Assert.Equal(model.Root, ToolTip.GetTip(scopeLabel));
        Assert.InRange(query.Bounds.Height, 24, 40);
        Assert.InRange(results.Bounds.Height, 140, 270);
        Assert.InRange(open.Bounds.Height, 22, 36);
        var queryTop = query.TranslatePoint(default, dialog)!.Value;
        var resultsTop = results.TranslatePoint(default, dialog)!.Value;
        var openTop = open.TranslatePoint(default, dialog)!.Value;
        Assert.True(queryTop.Y + query.Bounds.Height <= resultsTop.Y);
        Assert.True(resultsTop.Y + results.Bounds.Height <= openTop.Y);
        Assert.True(openTop.X + open.Bounds.Width < dialog.ClientSize.Width);

        dialog.KeyTextInput("scripts\\release BUILD");
        await UiTestHost.WaitForAsync(() => model.Matches is [{ RelativePath: "scripts/release/build.ps1" }]);
        query.SelectAll();
        dialog.KeyTextInput("build");
        await UiTestHost.WaitForAsync(() => results.ItemCount == 2 && results.SelectedIndex == 0 && open.IsEnabled);
        Assert.Equal(new[] { "scripts/dev/build.ps1", "scripts/release/build.ps1" }, model.Matches.Select(file => file.RelativePath));
        if (keyboard)
        {
            KeyInput(dialog, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(1, results.SelectedIndex);
            Assert.True(query.IsFocused);
            KeyInput(dialog, Key.Up, PhysicalKey.ArrowUp);
            Assert.Equal(0, results.SelectedIndex);
            KeyInput(dialog, Key.Down, PhysicalKey.ArrowDown);
        }
        else
        {
            KeyInput(dialog, Key.Down, PhysicalKey.ArrowDown);
            await UiTestHost.WaitForAsync(() => results.ContainerFromIndex(0) is ListBoxItem { Bounds.Height: >= 20 });
            var row = Assert.IsType<ListBoxItem>(results.ContainerFromIndex(0));
            Assert.Equal("scripts/dev/build.ps1", AutomationProperties.GetName(row));
            Click(dialog, row);
            Assert.Equal(0, results.SelectedIndex);
        }

        await UiTestHost.CaptureAsync(dialog, $"workspace-quick-open-{width}.png", shell.ContentRoot);
        if (keyboard)
        {
            KeyInput(dialog, Key.Enter, PhysicalKey.Enter);
        }
        else
        {
            Click(dialog, open);
        }

        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.SelectedDocument?.SourcePath == target && editor.TextArea.IsFocused);
        Assert.Equal(2, vm.Documents.Count);
        Assert.Equal(keyboard, vm.SelectedDocument!.IsDirty);
        Assert.Equal(keyboard ? "# unsaved release draft" : "# dev build", vm.SelectedDocument.Text);
        Assert.Same(scripts, vm.SelectedFileExplorerItem);
        Assert.False(scripts.IsExpanded);

        KeyInput(window, Key.P, PhysicalKey.P, RawInputModifiers.Control);
        Assert.True(command.IsFocused);
        KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Meta);
        var cancelled = await GetDialogAsync(window);
        KeyInput(cancelled, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !cancelled.IsVisible && command.IsFocused);

        var fileMenu = window.FindControl<MenuItem>("FileMenu")!;
        Click(window, fileMenu);
        await UiTestHost.WaitForAsync(() => fileMenu.IsSubMenuOpen && menuItem.IsEffectivelyVisible && menuItem.Bounds.Width > 0);
        Click(TopLevel.GetTopLevel(menuItem)!, menuItem);
        var fromMenu = await GetDialogAsync(window);
        KeyInput(fromMenu, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !fromMenu.IsVisible);

        Assert.True(explorer.Focus());
        KeyInput(window, Key.Enter, PhysicalKey.Enter);
        var fromExplorerKey = await GetDialogAsync(window);
        KeyInput(fromExplorerKey, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !fromExplorerKey.IsVisible && explorer.IsFocused);
    }

    [AvaloniaFact]
    public async Task KeyboardScrollsResultsAndFilteringStillSearchesBeyondTheDisplayLimit()
    {
        using var fixture = new Workspaces();
        for (var index = 0; index < 110; index++)
        {
            File.WriteAllText(Path.Combine(fixture.Second.FullName, $"task-{index:000}.ps1"), "# task");
        }

        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 800;
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(fixture.Second.FullName, TestContext.Current.CancellationToken);
        KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Control);
        var dialog = await GetDialogAsync(window);
        var query = dialog.FindControl<TextBox>("QuickOpenQuery")!;
        var results = dialog.FindControl<ListBox>("QuickOpenResults")!;
        var status = dialog.FindControl<TextBlock>("QuickOpenStatus")!;
        var open = dialog.FindControl<Button>("QuickOpenButton")!;
        dialog.KeyTextInput("task");
        await UiTestHost.WaitForAsync(() => results.ItemCount == 80 && results.SelectedIndex == 0);
        Assert.Contains("Showing 80 of 110", status.Text);
        var scroll = Assert.Single(results.GetVisualDescendants().OfType<ScrollViewer>());
        for (var index = 0; index < 14; index++)
        {
            KeyInput(dialog, Key.Down, PhysicalKey.ArrowDown);
        }

        Assert.True(query.IsFocused);
        Assert.Equal(14, results.SelectedIndex);
        await UiTestHost.WaitForAsync(() => scroll.Offset.Y > 0 && results.ContainerFromIndex(14) is ListBoxItem row &&
            row.TranslatePoint(default, scroll) is { Y: >= 0 } top && top.Y + row.Bounds.Height <= scroll.Bounds.Height);

        query.SelectAll();
        dialog.KeyTextInput("not-in-workspace");
        await UiTestHost.WaitForAsync(() => !open.IsEnabled && results.ItemCount == 0 && status.Text == "No matching files.");
        KeyInput(dialog, Key.Enter, PhysicalKey.Enter);
        Assert.True(dialog.IsVisible);

        query.SelectAll();
        dialog.KeyTextInput("task-109.ps1");
        await UiTestHost.WaitForAsync(() => results.ItemCount == 1 && results.SelectedIndex == 0 && open.IsEnabled);
        KeyInput(dialog, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.SelectedDocument?.Title == "task-109.ps1");
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateScanCannotPopulateMatchingFilesAfterCloseOrWorkspaceSwitch(bool switchWorkspace)
    {
        using var fixture = new Workspaces();
        var discovery = new GatedDiscovery();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileDiscovery>(discovery));
        var window = shell.Window;
        var vm = shell.ViewModel;
        var token = TestContext.Current.CancellationToken;
        await vm.OpenFolderAsync(fixture.First.FullName, token);
        KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Control);
        var first = await GetDialogAsync(window, loaded: false);
        var firstModel = Assert.IsType<WorkspaceQuickOpenViewModel>(first.DataContext);
        Assert.Empty(firstModel.Matches);
        var scanToken = await discovery.Started.Task.WaitAsync(token);

        try
        {
            if (switchWorkspace)
            {
                await vm.OpenFolderAsync(fixture.Second.FullName, token);
            }
            else
            {
                KeyInput(first, Key.Escape, PhysicalKey.Escape);
            }

            await UiTestHost.WaitForAsync(() => !first.IsVisible && scanToken.IsCancellationRequested);
            KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Control);
            var fresh = await GetDialogAsync(window);
            var freshModel = Assert.IsType<WorkspaceQuickOpenViewModel>(fresh.DataContext);
            discovery.Release.SetResult(new WorkspaceFileSnapshot([new WorkspaceFileMatch(fixture.Dev, "late.ps1")], false, 0));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Empty(firstModel.Matches);
            Assert.DoesNotContain(freshModel.Matches, match => match.RelativePath == "late.ps1");
            Assert.Contains(freshModel.Matches, match => match.RelativePath == (switchWorkspace ? "inspect.ps1" : "verify.ps1"));
            Assert.Single(vm.Documents);
            KeyInput(fresh, Key.Escape, PhysicalKey.Escape);
        }
        finally
        {
            discovery.Release.TrySetCanceled();
        }
    }

    [AvaloniaFact]
    public async Task WorkspaceChangeCancelsAFileReadEvenWhenTheServiceRepliesLate()
    {
        using var fixture = new Workspaces();
        var fileService = new GatedRead(fixture.Verify);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(fileService));
        var window = shell.Window;
        var vm = shell.ViewModel;
        var token = TestContext.Current.CancellationToken;
        await vm.OpenFolderAsync(fixture.First.FullName, token);
        var initial = vm.SelectedDocument;
        KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Control);
        var dialog = await GetDialogAsync(window);
        var model = Assert.IsType<WorkspaceQuickOpenViewModel>(dialog.DataContext);
        dialog.KeyTextInput("verify");
        await UiTestHost.WaitForAsync(() => model.Matches is [{ RelativePath: "verify.ps1" }]);
        KeyInput(dialog, Key.Enter, PhysicalKey.Enter);
        var readToken = await fileService.Started.Task.WaitAsync(token);
        try
        {
            Assert.False(model.CanOpen);
            await vm.OpenFolderAsync(fixture.Second.FullName, token);
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && readToken.IsCancellationRequested);
            fileService.Release.SetResult("# late file");
            await UiTestHost.WaitForAsync(() => model.CanOpen);
            Assert.Same(initial, vm.SelectedDocument);
            Assert.Single(vm.Documents);
        }
        finally
        {
            fileService.Release.TrySetCanceled();
        }
    }

    private static async Task<WorkspaceQuickOpenWindow> GetDialogAsync(MainWindow owner, bool loaded = true)
    {
        WorkspaceQuickOpenWindow? dialog = null;
        await UiTestHost.WaitForAsync(() =>
        {
            dialog = owner.OwnedWindows.OfType<WorkspaceQuickOpenWindow>().SingleOrDefault();
            return dialog is { IsVisible: true } && dialog.FindControl<TextBox>("QuickOpenQuery") is { IsFocused: true } &&
                (!loaded || dialog.FindControl<ListBox>("QuickOpenResults")!.ItemCount > 0);
        });
        return dialog!;
    }

    private static void Click(TopLevel root, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
    }

    private static void KeyInput(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        if (window.IsVisible)
        {
            window.KeyRelease(key, modifiers, physical, null);
        }
    }

    private sealed class Workspaces : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("psa-quick-open-");

        public Workspaces()
        {
            First = _root.CreateSubdirectory("automation-workspace");
            Second = _root.CreateSubdirectory("next-workspace");
            Dev = Write(First, "scripts/dev", "build.ps1", "# dev build");
            Release = Write(First, "scripts/release", "build.ps1", "# release build");
            Verify = Write(First, "", "verify.ps1", "# verify build");
            Write(Second, "", "inspect.ps1", "# inspect");
        }

        public DirectoryInfo First { get; }
        public DirectoryInfo Second { get; }
        public string Dev { get; }
        public string Release { get; }
        public string Verify { get; }

        private static string Write(DirectoryInfo root, string folder, string fileName, string text)
        {
            var file = Path.Combine(folder.Length == 0 ? root.FullName : root.CreateSubdirectory(folder).FullName, fileName);
            File.WriteAllText(file, text);
            return file;
        }

        public void Dispose() => _root.Delete(recursive: true);
    }

    private sealed class GatedDiscovery : IWorkspaceFileDiscovery
    {
        private readonly WorkspaceFileDiscovery _inner = new();
        public TaskCompletionSource<CancellationToken> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<WorkspaceFileSnapshot> Release { get; } = new();

        public Task<WorkspaceFileSnapshot> ScanAsync(string root, CancellationToken cancellationToken) =>
            Started.TrySetResult(cancellationToken) ? Release.Task : _inner.ScanAsync(root, cancellationToken);

        public Task<bool> CanOpenAsync(string root, string path, CancellationToken cancellationToken) =>
            _inner.CanOpenAsync(root, path, cancellationToken);
    }

    private sealed class GatedRead(string target) : IWorkspaceFileService
    {
        private readonly WorkspaceFileService _inner = new();
        public TaskCompletionSource<CancellationToken> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<string> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string directoryPath, CancellationToken cancellationToken = default) =>
            _inner.GetEntriesAsync(directoryPath, cancellationToken);

        public Task<string> ReadAllTextAsync(string filePath, CancellationToken cancellationToken = default) =>
            filePath == target && Started.TrySetResult(cancellationToken) ? Release.Task : _inner.ReadAllTextAsync(filePath, cancellationToken);

        public Task WriteAllTextAsync(string filePath, string content, CancellationToken cancellationToken = default) =>
            _inner.WriteAllTextAsync(filePath, content, cancellationToken);

        public Task<WorkspaceFileWriteResult> WriteExistingTextIfUnchangedAsync(string filePath, string expectedText, string content,
            CancellationToken cancellationToken = default) => _inner.WriteExistingTextIfUnchangedAsync(filePath, expectedText, content, cancellationToken);

        public Task CreateNewTextAsync(string filePath, string content, CancellationToken cancellationToken = default) =>
            _inner.CreateNewTextAsync(filePath, content, cancellationToken);
    }
}
