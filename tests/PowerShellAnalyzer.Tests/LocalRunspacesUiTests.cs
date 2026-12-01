using System.Management.Automation.Runspaces;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed partial class LocalRunspacesUiTests
{
    [AvaloniaFact]
    public async Task RefreshAndGoToOwnerUseTheExactTabAndLeaveUnmanagedTargetsAlone()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var workspace = shell.ViewModel;
        var first = Assert.Single(workspace.Runspaces);
        await workspace.NewRunspaceCommand.ExecuteAsync(null);
        var second = Assert.IsType<RunspaceTabViewModel>(workspace.SelectedRunspace);
        var document = workspace.SelectedDocument;
        second.CommandText = "'second draft'";
        first.CommandText = "'first draft'";
        first.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        var current = await workspace.DiscoverLocalRunspacesAsync(TestContext.Current.CancellationToken);
        using var independent = RunspaceFactory.CreateRunspace(InitialSessionState.CreateDefault2());
        independent.Open();
        independent.Name = Assert.Single(current, row => row.InstanceId == first.Session.ActiveLocalRunspaceId).Name;

        var window = Open(shell.Window);
        Assert.Same(window, Open(shell.Window));
        var viewModel = Assert.IsType<LocalRunspacesViewModel>(window.DataContext);
        var grid = window.FindControl<DataGrid>("LocalRunspacesGrid")!;
        var goTo = window.FindControl<Button>("GoToOwningTabButton")!;
        var refresh = window.FindControl<Button>("RefreshLocalRunspacesButton")!;
        await UiTestHost.WaitForAsync(() => refresh.IsEffectivelyEnabled && viewModel.SelectedRow?.InstanceId == second.Session.ActiveLocalRunspaceId);
        var unmanaged = Assert.Single(viewModel.Rows, row => row.InstanceId == independent.InstanceId);
        var firstRow = Assert.Single(viewModel.Rows, row => row.InstanceId == first.Session.ActiveLocalRunspaceId);
        Assert.Equal(firstRow.Name, unmanaged.Name);
        Assert.Equal("Unmanaged", unmanaged.Owner);
        Assert.Equal(first.Name, firstRow.Owner);
        grid.SelectedItem = unmanaged;
        Assert.False(goTo.IsEffectivelyEnabled);

        grid.SelectedItem = firstRow;
        Invoke(refresh);
        await UiTestHost.WaitForAsync(() => refresh.IsEffectivelyEnabled && viewModel.SelectedRow?.InstanceId == firstRow.InstanceId &&
            !ReferenceEquals(viewModel.SelectedRow, firstRow));
        Assert.True(goTo.IsEffectivelyEnabled);
        Assert.Same(second, workspace.SelectedRunspace);

        window.Width = window.MinWidth;
        await UiTestHost.WaitForAsync(() => window.Bounds.Width == window.MinWidth && grid.Bounds.Width > 0);
        var cells = grid.GetVisualDescendants().OfType<TextBlock>().Where(text => text.Classes.Contains("runspace-cell")).ToArray();
        Assert.Contains(cells, cell => cell.Text == first.Name && !cell.TextLayout.TextLines[0].HasCollapsed);
        Assert.Contains(cells, cell => cell.Text == firstRow.Name && !cell.TextLayout.TextLines[0].HasCollapsed);
        Assert.Contains(cells, cell => cell.Text == "Unmanaged" && !cell.TextLayout.TextLines[0].HasCollapsed);
        Assert.True(grid.Columns.Sum(column => column.ActualWidth) <= grid.Bounds.Width + 1);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "local-runspaces-owner-discovery.png", shell.ContentRoot)));

        Invoke(goTo);
        await UiTestHost.WaitForAsync(() => !window.IsVisible && ReferenceEquals(first, workspace.SelectedRunspace));
        Assert.Same(document, workspace.SelectedDocument);
        Assert.Equal("'first draft'", first.CommandText);
        Assert.Equal("'second draft'", second.CommandText);
        Assert.Equal(RunspaceWorkspaceTab.ResultsExplorer, first.SelectedWorkspaceTab);
        Assert.Equal(RunspaceState.Opened, independent.RunspaceStateInfo.State);
    }

    [AvaloniaFact]
    public async Task ClosingCancelsPendingRefreshAndLateReplyCannotPopulateReopenedWindow()
    {
        var manager = new DelayedDiscoveryManager();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IPowerShellSessionManager>(manager));
        var firstWindow = Open(shell.Window);
        var first = Assert.IsType<LocalRunspacesViewModel>(firstWindow.DataContext);
        await UiTestHost.WaitForAsync(() => manager.Requests.Count == 1);
        var pending = manager.Requests[0];
        firstWindow.Close();
        Assert.True(pending.Token.IsCancellationRequested);

        var secondWindow = Open(shell.Window);
        var second = Assert.IsType<LocalRunspacesViewModel>(secondWindow.DataContext);
        await UiTestHost.WaitForAsync(() => manager.Requests.Count == 2);
        manager.Requests[1].Reply.SetException(new InvalidOperationException("test probe failure"));
        await UiTestHost.WaitForAsync(() => second.Status == "Could not discover local runspaces: test probe failure");
        pending.Reply.SetResult([new(Guid.NewGuid(), 1, "stale", "Opened", "Available", LocalRunspaceOwnership.Unmanaged, null)]);
        await UiTestHost.WaitForAsync(() => !first.RefreshCommand.IsRunning);
        Assert.Empty(first.Rows);
        Assert.Empty(second.Rows);
        Assert.True(secondWindow.IsVisible);

        var refresh = secondWindow.FindControl<Button>("RefreshLocalRunspacesButton")!;
        Invoke(refresh);
        await UiTestHost.WaitForAsync(() => manager.Requests.Count == 3);
        var newId = Guid.NewGuid();
        manager.Requests[2].Reply.SetResult([new(newId, 2, "fresh", "Opened", "Available", LocalRunspaceOwnership.Unmanaged, null)]);
        await UiTestHost.WaitForAsync(() => second.Rows.SingleOrDefault()?.InstanceId == newId);
        Assert.False(secondWindow.FindControl<Button>("GoToOwningTabButton")!.IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public async Task NavigationRevalidatesTheOwnerAfterDiscovery()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var first = Assert.Single(shell.ViewModel.Runspaces);
        await shell.ViewModel.NewRunspaceCommand.ExecuteAsync(null);
        var second = Assert.IsType<RunspaceTabViewModel>(shell.ViewModel.SelectedRunspace);
        var window = Open(shell.Window);
        var viewModel = Assert.IsType<LocalRunspacesViewModel>(window.DataContext);
        var goTo = window.FindControl<Button>("GoToOwningTabButton")!;
        var id = first.Session.ActiveLocalRunspaceId;
        await UiTestHost.WaitForAsync(() => viewModel.Rows.Any(row => row.InstanceId == id));
        window.FindControl<DataGrid>("LocalRunspacesGrid")!.SelectedItem = Assert.Single(viewModel.Rows, row => row.InstanceId == id);
        await UiTestHost.WaitForAsync(() => goTo.IsEffectivelyEnabled);

        await first.Session.DisposeAsync();
        Invoke(goTo);
        Assert.True(window.IsVisible);
        Assert.Same(second, shell.ViewModel.SelectedRunspace);
        Assert.Contains("owning tab is no longer available", viewModel.Status, StringComparison.Ordinal);
        Assert.False(goTo.IsEffectivelyEnabled);
    }

    private static LocalRunspacesWindow Open(MainWindow window)
    {
        window.FindControl<MenuItem>("LocalRunspacesMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return Assert.Single(window.OwnedWindows.OfType<LocalRunspacesWindow>());
    }

    private static void Invoke(Button button) => Assert.IsAssignableFrom<IInvokeProvider>(ControlAutomationPeer.CreatePeerForElement(button)).Invoke();

    private sealed class DelayedDiscoveryManager : IPowerShellSessionManager
    {
        private readonly PowerShellSessionManager _inner = new(new ObjectInspectionService());
        public List<DiscoveryRequest> Requests { get; } = [];

        public Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken = default) =>
            _inner.CreateSessionAsync(name, cancellationToken);

        public Task<IReadOnlyList<LocalRunspaceInfo>> DiscoverLocalRunspacesAsync(CancellationToken cancellationToken = default)
        {
            var request = new DiscoveryRequest(cancellationToken);
            Requests.Add(request);
            return request.Reply.Task;
        }

        public ValueTask DisposeAsync() => _inner.DisposeAsync();

        public sealed record DiscoveryRequest(CancellationToken Token)
        {
            public TaskCompletionSource<IReadOnlyList<LocalRunspaceInfo>> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
