using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceLayoutUiTests
{
    [AvaloniaFact]
    public async Task RestoresTheRequestedDimensionsAndMaximizedModeAcrossWindowSizes()
    {
        using var files = new TestProfile();
        var token = TestContext.Current.CancellationToken;
        WorkbenchLayout saved;
        await using (var shell = await OpenAsync(files))
        {
            var (window, vm) = (shell.Window, shell.ViewModel);
            await vm.OpenFolderAsync(files.Root, token);
            await vm.OpenDocumentFromPathAsync(files.Script, token);
            await UiTestHost.WaitForAsync(() => Left(window).Bounds.Width > 220 && Right(window).Bounds.Width > 220);
            await DragAsync(window, "SidebarSplitter", new Vector(104, 0), () => Near(Left(window).Bounds.Width, 340));
            await DragAsync(window, "InspectorSplitter", new Vector(-108, 0), () => Near(Right(window).Bounds.Width, 348));
            var beforeOutput = Output(window).Bounds.Height;
            await DragAsync(window, "EditorSplitter", new Vector(0, 112),
                () => Near(Output(window).Bounds.Height, beforeOutput + 112));
            Click(window, Find<Button>(window, "DocumentSplitButton"));
            await UiTestHost.WaitForAsync(() => Editor(window).IsEditorSplit &&
                Find<GridSplitter>(window, "EditorPaneSplitter").IsEffectivelyVisible);
            var firstSplitPosition = Find<GridSplitter>(window, "EditorPaneSplitter").Bounds.X;
            await DragAsync(window, "EditorPaneSplitter", new Vector(38, 0),
                () => Near(Find<GridSplitter>(window, "EditorPaneSplitter").Bounds.X, firstSplitPosition + 38));

            window.KeyPress(Key.Down, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.ArrowDown, null);
            window.KeyRelease(Key.Down, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.ArrowDown, null);
            Assert.False(Output(window).IsEffectivelyVisible);
            saved = Assert.IsType<WorkbenchLayout>(vm.ReadWorkbenchLayout?.Invoke());
            Assert.Equal(WorkbenchCenterMode.Editor, saved.CenterMode);
            Assert.True(saved.EditorSplit);
            Assert.InRange(saved.RunspaceFraction, 0.58, 0.78);
            Assert.InRange(saved.PrimaryEditorFraction, 0.53, 0.8);
            Assert.True(saved.InspectorVisible);
            await CloseAsync(shell);
        }

        var store = new JsonWorkspaceSessionStore();
        Assert.Equal(saved, (await store.LoadAsync(files.Profile, token))?.Layout);
        await using (var shell = await OpenAsync(files, onShown: window =>
        {
            window.Width = 800;
            window.Height = 680;
        }))
        {
            var (window, vm) = (shell.Window, shell.ViewModel);
            await UiTestHost.WaitForAsync(() => window.ClientSize.Width == 800 && !Output(window).IsEffectivelyVisible &&
                Editor(window).IsEditorSplit && !Find<GridSplitter>(window, "EditorPaneSplitter").IsEffectivelyVisible);
            Assert.Equal(files.Script, vm.SelectedDocument?.SourcePath);
            Assert.False(Find<GridSplitter>(window, "EditorSplitter").IsEffectivelyVisible);
            Assert.True(Left(window).Bounds.Width < saved.SidebarWidth && Right(window).Bounds.Width < saved.InspectorWidth);
            Assert.InRange(Editor(window).Bounds.Width, 278, 400);
            Assert.Equal(saved.SidebarWidth, vm.ReadWorkbenchLayout!().SidebarWidth);
            Assert.Equal(saved.InspectorWidth, vm.ReadWorkbenchLayout!().InspectorWidth);
            await UiTestHost.CaptureAsync(window, "restored-workbench-narrow-editor.png", shell.ContentRoot);

            window.Width = 1440;
            window.Height = 960;
            window.KeyPress(Key.Down, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.ArrowDown, null);
            window.KeyRelease(Key.Down, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.ArrowDown, null);
            await UiTestHost.WaitForAsync(() => Output(window).IsEffectivelyVisible && Near(Left(window).Bounds.Width, saved.SidebarWidth) &&
                Near(Right(window).Bounds.Width, saved.InspectorWidth));
            var actual = vm.ReadWorkbenchLayout!();
            Assert.Equal(saved.RunspaceFraction, actual.RunspaceFraction, 8);
            Assert.Equal(saved.PrimaryEditorFraction, actual.PrimaryEditorFraction, 8);
            var split = Find<GridSplitter>(window, "EditorPaneSplitter");
            await UiTestHost.WaitForAsync(() => split.IsEffectivelyVisible && split.Bounds.Width is >= 4 and <= 6);
            Assert.Equal(saved.PrimaryEditorFraction,
                split.Bounds.X / (Editor(window).Bounds.Width - split.Bounds.Width), 2);
            var runspace = vm.SelectedRunspace!;
            Assert.Empty(runspace.ResultRows);
            await vm.RunDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 3);
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
            await UiTestHost.WaitForAsync(() => runspace.GroupedResultsTreeSource?.Rows.Count == 1);
            runspace.GroupedResultsTreeSource!.Expand(0);
            await UiTestHost.CaptureAsync(window, "restored-workbench-balanced.png", shell.ContentRoot);

            Click(window, Find<Button>(window, "ResetLayoutToolbarButton"));
            await UiTestHost.WaitForAsync(() => Near(Left(window).Bounds.Width, 236) && Near(Right(window).Bounds.Width, 240) &&
                !Editor(window).IsEditorSplit);
            Assert.Equal(0.5, vm.ReadWorkbenchLayout!().PrimaryEditorFraction);
            Assert.Equal(0.51, vm.ReadWorkbenchLayout!().RunspaceFraction, 4);
            await CloseAsync(shell);
        }
        var reset = Assert.IsType<WorkbenchLayout>((await store.LoadAsync(files.Profile, token))?.Layout);
        Assert.Equal((236d, 240d, false), (reset.SidebarWidth, reset.InspectorWidth, reset.EditorSplit));
    }

    [AvaloniaFact]
    public async Task ALayoutChangeDuringQuitCannotPublishStaleGeometry()
    {
        using var files = new TestProfile();
        var token = TestContext.Current.CancellationToken;
        var inner = new JsonWorkspaceSessionStore();
        var store = new GatedStore(inner);
        store.Release.SetResult();
        await using var shell = await OpenAsync(files, services => services.AddSingleton<IWorkspaceSessionStore>(store));

        store.GatePrepare = true;
        shell.Window.Close();
        await store.Prepared.Task.WaitAsync(token);
        try { shell.Window.SetInspectorPaneWidth(342); }
        finally { store.ReleasePrepare.TrySetResult(); }
        await UiTestHost.WaitForAsync(() => shell.ViewModel.StatusText.StartsWith("The workspace changed during quit", StringComparison.Ordinal));
        Assert.True(shell.Window.IsVisible);
        Assert.Null(await inner.LoadAsync(files.Profile, token));
        await CloseAsync(shell);
        Assert.Equal(342d, (await inner.LoadAsync(files.Profile, token))?.Layout?.InspectorWidth);
    }

    [AvaloniaFact]
    public async Task StartupWorkspaceLayoutDoesNotUndoNewerPaneInteraction()
    {
        using var files = new TestProfile();
        var token = TestContext.Current.CancellationToken;
        var inner = new JsonWorkspaceSessionStore();
        using (var checkpoint = await inner.PrepareAsync(files.Profile,
            new WorkspaceSession(files.Root, false, [new("demo.ps1", files.Script, 5, null, null)], 0)
            {
                Layout = new(370, 420, 0.36, true, WorkbenchCenterMode.Runspace, true, 0.29)
            }, token)) checkpoint.Commit();

        var store = new GatedStore(inner);
        var shown = new TaskCompletionSource<MainWindow>(TaskCreationOptions.RunContinuationsAsynchronously);
        var launch = OpenAsync(files, services => services.AddSingleton<IWorkspaceSessionStore>(store),
            window => shown.TrySetResult(window));
        var early = await shown.Task.WaitAsync(token);
        await store.Entered.Task.WaitAsync(token);
        try
        {
            early.SetSidebarPaneWidth(300);
            Assert.IsType<MainWindowViewModel>(early.DataContext).IsPropertyPaneVisible = false;
        }
        finally { store.Release.TrySetResult(); }

        await using var shell = await launch;
        Assert.Equal(files.Script, shell.ViewModel.SelectedDocument?.SourcePath);
        Assert.True(shell.ViewModel.IsFileExplorerVisible);
        Assert.False(shell.ViewModel.IsPropertyPaneVisible);
        Assert.True(Output(shell.Window).IsEffectivelyVisible && Editor(shell.Window).IsEffectivelyVisible);
        Assert.False(Editor(shell.Window).IsEditorSplit);
        await UiTestHost.WaitForAsync(() => Near(Left(shell.Window).Bounds.Width, 300));
    }

    [AvaloniaFact]
    public async Task LayoutOnlyChangeUpdatesOptInRecoveryWithoutReplacingDraft()
    {
        using var files = new TestProfile();
        var token = TestContext.Current.CancellationToken;
        await using var shell = await OpenAsync(files);
        var vm = shell.ViewModel;
        await vm.OpenDocumentFromPathAsync(files.Script, token);
        vm.SelectedDocument!.Text = "# keep this unsaved";
        await vm.ToggleWorkspaceCrashRecoveryCommand.ExecuteAsync(null);
        Assert.True(vm.WorkspaceCrashRecoveryEnabled);
        var file = Path.Combine(files.Profile, "Workspace", "session.json");
        shell.Window.SetInspectorPaneWidth(413);
        vm.IsPropertyPaneVisible = false;
        await UiTestHost.WaitForAsync(() =>
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(file));
            var layout = document.RootElement.GetProperty("session").GetProperty("layout");
            return layout.GetProperty("inspectorWidth").GetDouble() == 413 && !layout.GetProperty("inspectorVisible").GetBoolean();
        });
        var state = Assert.IsType<WorkspaceSession>(await new JsonWorkspaceSessionStore().LoadAsync(files.Profile, token));
        Assert.True(state.IsCrashCheckpoint);
        Assert.Equal("# keep this unsaved", Assert.Single(state.Tabs, tab => tab.Path == files.Script).Draft);
        Assert.Equal(TestProfile.Source, await File.ReadAllTextAsync(files.Script, token));
    }

    private static Task<UiShellHandle> OpenAsync(TestProfile files, Action<IServiceCollection>? configureServices = null,
        Action<MainWindow>? onShown = null) =>
        UiTestHost.LaunchMainWindowAsync(files.Profile, configureServices,
            workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled, onShown: onShown);

    private static async Task CloseAsync(UiShellHandle shell)
    {
        shell.Window.Close();
        await UiTestHost.WaitForAsync(() => !shell.Window.IsVisible);
    }

    private static async Task DragAsync(MainWindow window, string splitter, Vector translation, Func<bool> resized)
    {
        var grip = Find<GridSplitter>(window, splitter);
        var point = Center(grip, window);
        window.MouseDown(point, MouseButton.Left);
        window.MouseMove(point + translation, RawInputModifiers.LeftMouseButton);
        await UiTestHost.WaitForAsync(resized);
        window.MouseUp(point + translation, MouseButton.Left);
    }

    private static void Click(MainWindow window, Control control)
    {
        var point = Center(control, window);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private static Point Center(Control control, Window window) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    private static T Find<T>(Window window, string name) where T : Control => UiTestHost.FindRequiredDescendant<T>(window, name);
    private static Control Left(Window window) => Find<WorkbenchSidebarView>(window, "WorkbenchSidebar");
    private static Control Right(Window window) => Find<Border>(window, "InspectorPane");
    private static Control Output(Window window) => Find<RunspaceWorkspaceView>(window, "RunspaceWorkspace");
    private static DocumentAreaView Editor(Window window) => Find<DocumentAreaView>(window, "DocumentArea");
    private static bool Near(double actual, double expected) => Math.Abs(actual - expected) <= 1.1;

    private sealed class TestProfile : IDisposable
    {
        internal const string Source = """
            #region @1 Relay fleet
            $sites = 'Harbor', 'Ridge', 'Summit'
            foreach ($site in $sites) {
                [pscustomobject]@{
                    Site   = $site
                    Ready  = $true
                    P95Ms  = 37
                }
            }
            #endregion
            """;
        private readonly DirectoryInfo _sandbox = Directory.CreateTempSubdirectory("psa-workbench-layout-");
        internal string Root { get; }
        internal string Profile { get; }
        internal string Script => Path.Combine(Root, "demo.ps1");
        internal TestProfile()
        {
            Root = _sandbox.CreateSubdirectory("test-workspace").FullName;
            Profile = _sandbox.CreateSubdirectory("isolated-profile").FullName;
            File.WriteAllText(Script, Source);
        }
        public void Dispose() => _sandbox.Delete(recursive: true);
    }

    private sealed class GatedStore(IWorkspaceSessionStore inner) : IWorkspaceSessionStore
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Prepared { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ReleasePrepare { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool GatePrepare { get; set; }

        public Task<IDisposable?> TryAcquireAsync(string root, CancellationToken token) => inner.TryAcquireAsync(root, token);

        public async Task<WorkspaceSession?> LoadAsync(string root, CancellationToken token)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(token);
            return await inner.LoadAsync(root, token);
        }

        public async Task<IWorkspaceSessionCheckpoint> PrepareAsync(string root, WorkspaceSession session, CancellationToken token)
        {
            var prepared = await inner.PrepareAsync(root, session, token);
            if (GatePrepare)
            {
                GatePrepare = false;
                Prepared.TrySetResult();
                await ReleasePrepare.Task.WaitAsync(token);
            }
            return prepared;
        }
    }
}
