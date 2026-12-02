using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class RunspaceLifecycleUiTests
{
    [AvaloniaFact]
    public async Task RenameAndCloseAnInactiveTabWithoutTakingFocusOrTouchingTheOtherSession()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var workspace = shell.ViewModel;
        var first = Assert.Single(workspace.Runspaces);
        var document = workspace.SelectedDocument!;
        document.Text = "# shared pipeline draft\nGet-Process";
        await RunAsync(workspace, first, "$firstSignal = 71; $firstSignal");
        first.CommandText = "$firstSignal |";
        first.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        await workspace.NewRunspaceCommand.ExecuteAsync(null);
        var second = workspace.SelectedRunspace!;
        await RunAsync(workspace, second, "$secondSignal = 29; $secondSignal");
        second.CommandText = "$secondSignal |";
        var secondId = second.Session.ActiveLocalRunspaceId;

        var rename = await OpenActionAsync(window, "RenameRunspaceMenuItem");
        var input = rename.FindControl<TextBox>("NameInput")!;
        var confirm = rename.FindControl<Button>("ConfirmRunspaceActionButton")!;
        input.Text = "RUNSPACE1";
        await UiTestHost.WaitForAsync(() => !confirm.IsEnabled);
        input.Text = "Peer / invalid";
        await UiTestHost.WaitForAsync(() => !confirm.IsEnabled);
        input.Text = "  Sensor lab  ";
        await UiTestHost.WaitForAsync(() => confirm.IsEnabled && confirm.Bounds.Width > 0);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        Click(rename, confirm);
        await UiTestHost.WaitForAsync(() => second.Name == "Sensor lab");
        Assert.Equal(secondId, second.Session.ActiveLocalRunspaceId);
        Assert.Equal(29, Native(second).SessionStateProxy.GetVariable("secondSignal"));
        Assert.Equal("$secondSignal |", second.CommandText);
        var rows = await workspace.DiscoverLocalRunspacesAsync(TestContext.Current.CancellationToken);
        Assert.Equal(second.Name, Assert.Single(rows, row => row.InstanceId == secondId).OwnerName);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "runspace-lifecycle-named-tabs.png", shell.ContentRoot)));

        var closeButton = await GetTabCloseButtonAsync(window, first);
        Click(window, closeButton);
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<RunspaceActionWindow>().Any());
        var close = Assert.Single(window.OwnedWindows.OfType<RunspaceActionWindow>());
        Assert.Equal(first.Name, close.FindControl<TextBlock>("ActionTarget")!.Text);
        Assert.Same(second, workspace.SelectedRunspace);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(close, "runspace-lifecycle-close.png", shell.ContentRoot)));
        await ConfirmAsync(close);
        await UiTestHost.WaitForAsync(() => workspace.Runspaces.Count == 1 && first.Session.ActiveLocalRunspaceId is null);
        Assert.Same(second, workspace.SelectedRunspace);
        Assert.Same(document, workspace.SelectedDocument);
        Assert.True(document.IsDirty);
        Assert.Equal("$secondSignal |", second.CommandText);
        Assert.Equal(29, Native(second).SessionStateProxy.GetVariable("secondSignal"));
        Assert.False(window.FindControl<MenuItem>("CloseRunspaceMenuItem")!.IsEnabled);
    }

    [AvaloniaFact]
    public async Task ResetTheOnlyTabKeepsItsNameAndSavedBreakpointSlotButClearsLiveState()
    {
        var root = Directory.CreateTempSubdirectory("psa-runspace-reset-");
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(root.FullName, persistBreakpoints: true);
            var workspace = shell.ViewModel;
            var window = shell.Window;
            var original = Assert.Single(workspace.Runspaces);
            Assert.True(workspace.TryRenameRunspace(original, "Relay station"));
            var slot = original.WorkspaceSlot;
            var oldId = original.Session.ActiveLocalRunspaceId;
            var document = workspace.SelectedDocument!;
            document.Text = "# keep this shared script\n'$relay'";
            var (point, error) = await workspace.AddNamedBreakpointAsync(original, BreakpointKind.Command, "Get-Process",
                VariableBreakpointAccess.Write, sourcePath: null);
            Assert.Null(error);
            Assert.NotNull(point);
            await RunAsync(workspace, original, "$relay = 48; $relay");
            original.CommandText = "$relay |";
            original.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
            Assert.NotEmpty(original.VisibleResultRows);

            var action = await OpenActionAsync(window, "ResetRunspaceMenuItem");
            Assert.Contains("fresh session", action.FindControl<TextBlock>("ActionDescription")!.Text);
            await ConfirmAsync(action);
            await UiTestHost.WaitForAsync(() => workspace.Runspaces.Count == 1 && workspace.SelectedRunspace is { } selected &&
                !ReferenceEquals(selected, original) && workspace.StatusText.Contains("Reset", StringComparison.Ordinal));
            var reset = workspace.SelectedRunspace!;
            Assert.Equal("Relay station", reset.Name);
            Assert.Equal(slot, reset.WorkspaceSlot);
            Assert.NotEqual(oldId, reset.Session.ActiveLocalRunspaceId);
            Assert.Null(original.Session.ActiveLocalRunspaceId);
            Assert.Null(Native(reset).SessionStateProxy.PSVariable.Get("relay"));
            Assert.Empty(reset.CommandText);
            Assert.Empty(reset.VisibleResultRows);
            Assert.False(reset.TryMoveHistory(-1));
            Assert.Equal("Get-Process", Assert.Single(reset.Breakpoints).Trigger);
            Assert.Same(document, workspace.SelectedDocument);
            Assert.True(document.IsDirty);
            await workspace.FlushProfileWritesAsync();
            var store = shell.Host.Services.GetRequiredService<IBreakpointWorkspaceStore>();
            Assert.Equal(slot, Assert.Single(await store.LoadAsync(root.FullName, TestContext.Current.CancellationToken)).RunspaceName);
        }
        finally { root.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task ACloseReviewCannotDiscardACommandAdmittedAfterTheDialogOpened()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var workspace = shell.ViewModel;
        await workspace.NewRunspaceCommand.ExecuteAsync(null);
        var tab = workspace.SelectedRunspace!;
        var id = tab.Session.ActiveLocalRunspaceId;
        var action = await OpenActionAsync(shell.Window, "CloseRunspaceMenuItem");
        await RunAsync(workspace, tab, "$reviewedAfter = 'keep me'");
        await ConfirmAsync(action);
        await UiTestHost.WaitForAsync(() => !action.IsVisible && workspace.StatusText.Contains("runspace changed", StringComparison.Ordinal));
        Assert.Equal(2, workspace.Runspaces.Count);
        Assert.Same(tab, workspace.SelectedRunspace);
        Assert.Equal(id, tab.Session.ActiveLocalRunspaceId);
        Assert.Equal("keep me", Native(tab).SessionStateProxy.GetVariable("reviewedAfter"));
    }

    [AvaloniaFact]
    public async Task ClosingTheSelectedTabFromItsContextMenuUsesTheNextTabAndKeepsItsSlotReusable()
    {
        var root = Directory.CreateTempSubdirectory("psa-runspace-close-");
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(root.FullName, persistBreakpoints: true);
            var workspace = shell.ViewModel;
            var first = Assert.Single(workspace.Runspaces);
            await workspace.NewRunspaceCommand.ExecuteAsync(null);
            var middle = workspace.SelectedRunspace!;
            var oldId = middle.Session.ActiveLocalRunspaceId;
            var (point, error) = await workspace.AddNamedBreakpointAsync(middle, BreakpointKind.Command, "Get-Location",
                VariableBreakpointAccess.Write, sourcePath: null);
            Assert.Null(error);
            Assert.NotNull(point);
            await workspace.NewRunspaceCommand.ExecuteAsync(null);
            var last = workspace.SelectedRunspace!;
            workspace.SelectedRunspace = middle;
            var anchor = shell.Window.GetVisualDescendants().OfType<Border>().Single(border =>
                border.Classes.Contains("runspace-tab") && ReferenceEquals(border.DataContext, middle));
            Click(shell.Window, anchor, MouseButton.Right);
            await UiTestHost.WaitForAsync(() => anchor.ContextMenu?.IsOpen == true);
            var action = Assert.Single(anchor.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Close Runspace..."));
            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            anchor.ContextMenu.Close();
            await UiTestHost.WaitForAsync(() => shell.Window.OwnedWindows.OfType<RunspaceActionWindow>().Any());
            await ConfirmAsync(Assert.Single(shell.Window.OwnedWindows.OfType<RunspaceActionWindow>()));
            await UiTestHost.WaitForAsync(() => workspace.Runspaces.Count == 2 && workspace.NewRunspaceCommand.CanExecute(null));
            Assert.Same(last, workspace.SelectedRunspace);
            Assert.Equal([first, last], workspace.Runspaces.ToArray());
            Assert.Empty(last.Breakpoints);
            await workspace.NewRunspaceCommand.ExecuteAsync(null);
            var reopened = workspace.SelectedRunspace!;
            Assert.NotEqual(oldId, reopened.Session.ActiveLocalRunspaceId);
            Assert.Equal(middle.WorkspaceSlot, reopened.WorkspaceSlot);
            Assert.Equal("Get-Location", Assert.Single(reopened.Breakpoints).Trigger);
        }
        finally { root.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task ReplacementPreparedAfterADraftChangeIsDisposedWithoutReplacingTheOriginal()
    {
        var manager = new DeferredCreationManager();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IPowerShellSessionManager>(manager));
        var workspace = shell.ViewModel;
        var original = Assert.Single(workspace.Runspaces);
        await RunAsync(workspace, original, "$originalValue = 42");
        var action = await OpenActionAsync(shell.Window, "ResetRunspaceMenuItem");
        try
        {
            await ConfirmAsync(action);
            await manager.Preparing.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            original.CommandText = "$originalValue |";
        }
        finally { manager.Release.TrySetResult(); }

        await UiTestHost.WaitForAsync(() => workspace.StatusText.Contains("runspace changed", StringComparison.Ordinal));
        Assert.Same(original, Assert.Single(workspace.Runspaces));
        Assert.Same(original, workspace.SelectedRunspace);
        Assert.Equal(42, Native(original).SessionStateProxy.GetVariable("originalValue"));
        Assert.Equal("$originalValue |", original.CommandText);
        Assert.NotNull(manager.Discarded);
        Assert.Null(manager.Discarded.ActiveLocalRunspaceId);
    }

    private static System.Management.Automation.Runspaces.Runspace Native(RunspaceTabViewModel tab) =>
        Assert.IsType<PowerShellSession>(tab.Session).NativeRunspace;

    private static async Task RunAsync(MainWindowViewModel workspace, RunspaceTabViewModel tab, string command)
    {
        Assert.Same(tab, workspace.SelectedRunspace);
        tab.CommandText = command;
        await workspace.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !tab.IsBusy);
    }

    private static async Task<RunspaceActionWindow> OpenActionAsync(Window window, string menuName)
    {
        var item = window.FindControl<MenuItem>(menuName)!;
        Assert.True(item.IsEnabled);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<RunspaceActionWindow>().Any());
        return Assert.Single(window.OwnedWindows.OfType<RunspaceActionWindow>());
    }

    private static async Task<Button> GetTabCloseButtonAsync(Window window, RunspaceTabViewModel target)
    {
        Button? button = null;
        await UiTestHost.WaitForAsync(() => (button = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(candidate =>
            candidate.Name == "RunspaceTabCloseButton" && ReferenceEquals(candidate.DataContext, target))) is { IsEffectivelyEnabled: true, Bounds.Width: > 0 });
        return button!;
    }

    private static async Task ConfirmAsync(RunspaceActionWindow window)
    {
        var confirm = window.FindControl<Button>("ConfirmRunspaceActionButton")!;
        await UiTestHost.WaitForAsync(() => confirm.IsEnabled && confirm.Bounds.Width > 0);
        Click(window, confirm);
    }

    private static void Click(Window window, Control control, MouseButton button = MouseButton.Left)
    {
        var center = control.TranslatePoint(control.Bounds.Center - control.Bounds.Position, window)!.Value;
        window.MouseDown(center, button);
        if (window.IsVisible) window.MouseUp(center, button);
    }

    private sealed class DeferredCreationManager : IPowerShellSessionManager
    {
        private readonly PowerShellSessionManager _inner = new(new ObjectInspectionService());
        private int _created;
        public TaskCompletionSource Preparing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IPowerShellSession? Discarded { get; private set; }

        public async Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _created) == 2)
            {
                Preparing.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }
            return await _inner.CreateSessionAsync(name, cancellationToken);
        }

        public async ValueTask CloseSessionAsync(IPowerShellSession session)
        {
            await _inner.CloseSessionAsync(session);
            Discarded = session;
        }

        public ValueTask DisposeAsync() => _inner.DisposeAsync();
    }
}
