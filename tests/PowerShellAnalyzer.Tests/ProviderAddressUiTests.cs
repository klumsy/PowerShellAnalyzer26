using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ProviderAddressUiTests
{
    [AvaloniaFact]
    public async Task AddressAndHistoryBrowseLiteralFilesAndProvidersWithoutChangingThePrompt()
    {
        var folder = Directory.CreateTempSubdirectory("psa-provider-nav-");
        try
        {
            var container = folder.CreateSubdirectory("Telemetry [2026]'");
            var path = Path.Combine(container.FullName, "relay [1].ps1");
            await File.WriteAllTextAsync(path, "# address fixture", TestContext.Current.CancellationToken);
            container.CreateSubdirectory("Archive");
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var (owner, window) = (shell.ViewModel, shell.Window);
            window.Width = 1040;
            window.Height = 760;
            var runspace = Assert.Single(owner.Runspaces);
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
            var draft = "'pending REPL input'";
            runspace.CommandText = draft;
            var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
            var address = workspace.FindControl<TextBox>("ProviderAddressBox")!;
            var tabs = workspace.FindControl<TabControl>("ProviderDetailsTabs")!;
            var tree = workspace.FindControl<TreeDataGrid>("ProviderTreeGrid")!;
            var back = workspace.FindControl<Button>("ProviderAddressBack")!;
            var forward = workspace.FindControl<Button>("ProviderAddressForward")!;
            var current = workspace.FindControl<Button>("ProviderBrowseCurrentLocation")!;

            await UiTestHost.WaitForAsync(() => current.IsEffectivelyVisible && current.IsEffectivelyEnabled && address.Bounds.Width > 100 &&
                !string.IsNullOrEmpty(runspace.CurrentLocationPath) && !string.IsNullOrEmpty(runspace.ConsoleTranscript));
            var original = runspace.CurrentLocationPath;
            var transcript = runspace.ConsoleTranscript;
            var source = runspace.ProviderTreeSource!;
            Assert.True(current.Focus());
            Press(Key.L, PhysicalKey.L, RawInputModifiers.Control);
            Assert.True(address.IsFocused);
            await VisitAsync(container.FullName);
            await UiTestHost.WaitForAsync(() => runspace.ProviderChildren.Count == 2);
            Assert.Equal(1, tabs.SelectedIndex);
            Assert.Equal(container.FullName, runspace.SelectedProvider?.DisplayPath);
            Assert.Equal(container.FullName, address.Text);
            Assert.Equal(RunspaceTabViewModel.AddressOf(runspace.SelectedProvider), runspace.ProviderAddressToBrowse);
            Assert.Same(runspace.SelectedProvider, source.RowSelection!.SelectedItem);
            Assert.Same(source, tree.Source);
            Assert.False(back.IsEnabled);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "provider-address-1040.png", shell.ContentRoot)));

            await VisitAsync(path);
            Assert.Equal(0, tabs.SelectedIndex);
            Assert.Equal(path, runspace.SelectedProvider?.DisplayPath);
            Assert.True(owner.OpenSelectedProviderItemCommand.CanExecute(null));
            Assert.True(back.IsEnabled);
            var selected = runspace.SelectedProvider;
            await VisitAsync(Path.Combine(container.FullName, "missing*.ps1"), expectError: true);
            Assert.Same(selected, runspace.SelectedProvider);
            Press(Key.Escape, PhysicalKey.Escape);
            Assert.Null(runspace.ProviderAddressError);
            Assert.Equal(RunspaceTabViewModel.DisplayAddressOf(selected), address.Text);

            Click(back);
            await UiTestHost.WaitForAsync(() => runspace.SelectedProvider?.DisplayPath == container.FullName && forward.IsEnabled);
            Click(forward);
            await UiTestHost.WaitForAsync(() => runspace.SelectedProvider?.DisplayPath == path && !forward.IsEnabled);
            await VisitAsync("Env:");
            Assert.Equal("Environment", runspace.SelectedProvider?.ProviderName);
            Assert.Equal("Env:", address.Text);
            Click(current);
            try
            {
                await UiTestHost.WaitForAsync(() => runspace.SelectedProvider?.DisplayPath == original);
            }
            catch (TimeoutException error)
            {
                throw new InvalidOperationException($"Initial location '{original}', reported location '{runspace.CurrentLocationPath}', " +
                    $"selected path '{runspace.SelectedProvider?.DisplayPath}', address '{runspace.ProviderAddress}', " +
                    $"lookup error '{runspace.ProviderAddressError}', current action enabled {current.IsEffectivelyEnabled}.", error);
            }
            Assert.Equal(original, runspace.CurrentLocationPath);
            Assert.Equal(draft, runspace.CommandText);
            Assert.Equal(transcript, runspace.ConsoleTranscript);

            var savedAddress = runspace.ProviderAddress;
            await owner.NewRunspaceCommand.ExecuteAsync(null);
            var peer = owner.SelectedRunspace!;
            peer.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
            Assert.Empty(peer.ProviderAddress);
            Assert.False(peer.CanGoBackProviderAddress);
            owner.SelectedRunspace = runspace;
            Assert.Equal(savedAddress, address.Text);
            Assert.True(back.IsEnabled);

            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            var compact = workspace.FindControl<Button>("ProviderCompactAddressButton")!;
            var pane = workspace.FindControl<Grid>("ProviderExplorerPane")!;
            await UiTestHost.WaitForAsync(() => compact.IsEffectivelyVisible && !address.IsEffectivelyVisible &&
                Math.Abs(tree.Bounds.Height - pane.Bounds.Height) < 1);
            var treeHeight = tree.Bounds.Height;
            Click(compact);
            await UiTestHost.WaitForAsync(() => address.IsEffectivelyVisible && address.IsFocused);
            Assert.Equal(treeHeight, tree.Bounds.Height);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "provider-address-overlay-700.png", shell.ContentRoot)));
            await VisitAsync(container.FullName);
            await UiTestHost.WaitForAsync(() => !address.IsEffectivelyVisible && runspace.ProviderChildren.Count == 2);
            Assert.Equal(treeHeight, tree.Bounds.Height);
            Assert.Equal(original, runspace.CurrentLocationPath);

            async Task VisitAsync(string text, bool expectError = false)
            {
                Assert.True(address.Focus());
                address.SelectAll();
                window.KeyTextInput(text);
                Assert.Equal(text, runspace.ProviderAddress);
                var prior = runspace.SelectedProvider;
                Press(Key.Enter, PhysicalKey.Enter);
                await UiTestHost.WaitForAsync(() => runspace.CanBrowseProviderAddress &&
                    (expectError ? runspace.ProviderAddressError is not null : !ReferenceEquals(prior, runspace.SelectedProvider)));
            }

            void Click(Control control)
            {
                var point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }

            void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                window.KeyPress(key, modifiers, physical, null);
                window.KeyRelease(key, modifiers, physical, null);
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task NamedDriveRootStaysFixedAndUpReusesTheExistingTreeAndHistory()
    {
        var folder = Directory.CreateTempSubdirectory("psa-provider-up-");
        try
        {
            var container = folder.CreateSubdirectory("Relay [stage]'");
            var file = Path.Combine(container.FullName, "service [1].ps1");
            await File.WriteAllTextAsync(file, "# provider address", TestContext.Current.CancellationToken);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var (owner, window) = (shell.ViewModel, shell.Window);
            window.Width = 1060;
            window.Height = 790;
            var runspace = owner.SelectedRunspace!;
            await UiTestHost.WaitForAsync(() => !string.IsNullOrEmpty(runspace.CurrentLocationPath));
            var path = folder.FullName.Replace("'", "''", StringComparison.Ordinal);
            runspace.CommandText = $"New-PSDrive -Name PsaRelay -PSProvider FileSystem -Root '{path}' -Scope Global | Out-Null; " +
                "Set-Location -LiteralPath 'PsaRelay:/Relay [stage]'''";
            await owner.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.CurrentLocationPath?.StartsWith("PsaRelay:", StringComparison.Ordinal) == true);
            var original = runspace.CurrentLocationPath;
            var transcript = runspace.ConsoleTranscript;
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
            await owner.RefreshProvidersCommand.ExecuteAsync(null);
            var source = runspace.ProviderTreeSource!;
            var root = Assert.Single(source.Items, item => item.Name == "PsaRelay");
            var existingEnv = Assert.Single(source.Items, item => item.Name == "Env");
            var totalRoots = source.Items.Count();
            Assert.Equal(folder.FullName, root.DisplayPath);
            var rootIndex = new IndexPath(source.Items.ToList().IndexOf(root));
            source.RowSelection!.SelectedIndex = rootIndex;
            await UiTestHost.WaitForAsync(() => root.HasLoadedChildren);
            var child = Assert.Single(root.Children);
            Assert.Equal(container.Name, child.Name);
            var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
            var input = workspace.FindControl<TextBox>("ProviderAddressBox")!;
            var up = workspace.FindControl<Button>("ProviderAddressUp")!;
            var back = workspace.FindControl<Button>("ProviderAddressBack")!;
            var forward = workspace.FindControl<Button>("ProviderAddressForward")!;
            var current = workspace.FindControl<Button>("ProviderBrowseCurrentLocation")!;
            Assert.False(up.IsEnabled);

            await VisitAsync("PsaRelay:/" + container.Name + "/", child);
            Assert.True(source.RowSelection.SelectedIndex.Count > 1);
            Assert.Equal(totalRoots, source.Items.Count());
            await UiTestHost.WaitForAsync(() => child.HasLoadedChildren && up.IsEnabled);
            var leaf = Assert.Single(child.Children);
            await VisitAsync("PsaRelay:/" + container.Name + "/" + Path.GetFileName(file), leaf);
            Assert.Equal(file, leaf.DisplayPath);
            input.Focus();
            Press(Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedProvider, child) && child.HasLoadedChildren);
            Click(up);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedProvider, root) && back.IsEnabled && !up.IsEnabled);
            Click(back);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedProvider, child) && forward.IsEnabled);
            await VisitAsync("Env:", existingEnv);
            Assert.False(up.IsEnabled);
            Assert.False(forward.IsEnabled);
            Click(current);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedProvider, child) && child.HasLoadedChildren);
            Assert.Equal(original, runspace.CurrentLocationPath);
            Assert.Equal(transcript, runspace.ConsoleTranscript);
            Assert.Equal(totalRoots, source.Items.Count());
            Assert.Null(runspace.ProviderAddressRoot);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "provider-named-drive-navigation.png", shell.ContentRoot)));

            async Task VisitAsync(string address, ProviderItemViewModel item)
            {
                Assert.True(input.Focus());
                input.Text = address;
                Press(Key.Enter, PhysicalKey.Enter);
                await UiTestHost.WaitForAsync(() => runspace.CanBrowseProviderAddress && ReferenceEquals(runspace.SelectedProvider, item));
            }
            void Click(Control control)
            {
                var point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }
            void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                window.KeyPress(key, modifiers, physical, null);
                window.KeyRelease(key, modifiers, physical, null);
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    [AvaloniaTheory]
    [InlineData("edit")]
    [InlineData("tab")]
    [InlineData("runspace")]
    public async Task AResolvedOldAddressCannotTakeOverANewerContext(string change)
    {
        var sessions = new DelayedProviderSessions();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IPowerShellSessionManager>(sessions));
        var owner = shell.ViewModel;
        var runspace = Assert.Single(owner.Runspaces);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
        await UiTestHost.WaitForAsync(() => runspace.CanBrowseProviderAddress);
        runspace.ProviderAddress = "Env:";
        var pending = owner.BrowseProviderAddressAsync(runspace, "Env:", historyIndex: null);
        var token = await sessions.Entered.Task.WaitAsync(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken);
        Assert.False(runspace.CanBrowseProviderAddress);
        if (change == "edit") runspace.ProviderAddress = "Alias:";
        else if (change == "tab")
        {
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Console;
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
        }
        else
        {
            await owner.NewRunspaceCommand.ExecuteAsync(null);
            owner.SelectedRunspace = runspace;
        }
        Assert.True(token.IsCancellationRequested);
        sessions.Reply.SetResult(new(new("Env", "Env:", true, "Environment", null, null) { LocationPath = "Env:" }, null));
        Assert.Null(await pending);
        Assert.Null(runspace.ProviderAddressRoot);
        Assert.Null(runspace.SelectedProvider);
        Assert.Equal(change == "edit" ? "Alias:" : "Env:", runspace.ProviderAddress);
        Assert.True(runspace.CanBrowseProviderAddress);
    }

    private sealed class DelayedProviderSessions : IPowerShellSessionManager
    {
        internal TaskCompletionSource<CancellationToken> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<ProviderPathResolution> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken)
        {
            var session = DispatchProxy.Create<IPowerShellSession, DelayedPath>();
            ((DelayedPath)(object)session).Initialize(new PowerShellSession(name), Entered, Reply);
            return Task.FromResult(session);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public class DelayedPath : DispatchProxy
    {
        private PowerShellSession _session = null!;
        private TaskCompletionSource<CancellationToken> _entered = null!;
        private TaskCompletionSource<ProviderPathResolution> _reply = null!;

        internal void Initialize(PowerShellSession session, TaskCompletionSource<CancellationToken> entered,
            TaskCompletionSource<ProviderPathResolution> reply) => (_session, _entered, _reply) = (session, entered, reply);

        protected override object? Invoke(MethodInfo? method, object?[]? arguments)
        {
            if (method?.Name == nameof(IPowerShellSession.TryResolveProviderPathAsync) && arguments is [_, _, CancellationToken token])
            {
                _entered.TrySetResult(token);
                return _reply.Task;
            }
            return method?.Invoke(_session, arguments);
        }
    }
}
