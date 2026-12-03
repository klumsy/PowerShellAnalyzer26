using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class StopAllRunspacesUiTests
{
    [AvaloniaFact]
    public async Task PaletteAndMenuStopTwoBackgroundRunsWithoutChangingAnIdleTabOrItsDraft()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        Assert.False(vm.CanReviewStopAllRunspaces);
        var import = vm.SelectedRunspace!;
        Assert.True(vm.TryRenameRunspace(import, "Fleet import"));
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var inventory = vm.SelectedRunspace!;
        Assert.True(vm.TryRenameRunspace(inventory, "Inventory review"));
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var idle = vm.SelectedRunspace!;
        await StartAsync(vm, import, "'import started'; Start-Sleep -Seconds 45; 'must not finish import'");
        await StartAsync(vm, inventory, "'inventory started'; Read-Host 'Wait for review'");
        await UiTestHost.WaitForAsync(() => import.ConsoleTranscript.Contains("import started", StringComparison.Ordinal) &&
            inventory.PendingHostPrompt is not null && inventory.ConsoleTranscript.Contains("inventory started", StringComparison.Ordinal));
        var input = inventory.PendingHostPrompt!;
        vm.SelectedRunspace = idle;
        idle.CommandText = "# work to keep";
        var command = UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox");
        Assert.True(command.Focus());
        Assert.True(vm.CanReviewStopAllRunspaces);

        window.FindControl<MenuItem>("CommandPaletteMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<CommandPaletteWindow>().Any(dialog => dialog.IsVisible));
        var palette = Assert.Single(window.OwnedWindows.OfType<CommandPaletteWindow>());
        palette.KeyTextInput("stop all");
        Assert.Equal("Stop All...", Assert.IsType<CommandPaletteViewModel>(palette.DataContext).Selected?.Title);
        palette.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        var review = await FindReviewAsync(window);
        var rows = Assert.IsType<ReviewedRunspace[]>(review.FindControl<ItemsControl>("ReviewedRunspaceList")!.ItemsSource);
        Assert.Equal(["Fleet import", "Inventory review"], rows.Select(row => row.Name));
        Assert.Equal(["Running", "Waiting for input"], rows.Select(row => row.State));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(review, "stop-all-runspaces-review.png", shell.ContentRoot)));

        review.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => !review.IsVisible && command.IsFocused);
        Assert.True(import.IsBusy);
        Assert.Same(input, inventory.PendingHostPrompt);
        Assert.Same(idle, vm.SelectedRunspace);

        window.FindControl<MenuItem>("StopAllRunspacesMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        review = await FindReviewAsync(window);
        await ConfirmAsync(review);
        await UiTestHost.WaitForAsync(() => !import.IsBusy && !inventory.IsBusy && inventory.PendingHostPrompt is null && !review.IsVisible);
        Assert.Equal("Execution stopped.", import.StatusText);
        Assert.Equal("Execution stopped.", inventory.StatusText);
        Assert.Null(inventory.ReviewableExecution);
        Assert.DoesNotContain("must not finish import", import.ConsoleTranscript, StringComparison.Ordinal);
        Assert.Contains("import started", import.ConsoleTranscript, StringComparison.Ordinal);
        Assert.Contains("inventory started", inventory.ConsoleTranscript, StringComparison.Ordinal);
        Assert.Same(idle, vm.SelectedRunspace);
        Assert.Equal("# work to keep", idle.CommandText);
        Assert.Equal(3, vm.Runspaces.Count);
        Assert.False(vm.CanReviewStopAllRunspaces);
    }

    [AvaloniaFact]
    public async Task StopsAnUnchangedPeerButSkipsAReplacementCommandAfterReview()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var selected = vm.SelectedRunspace!;
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var peer = vm.SelectedRunspace!;
        await StartAsync(vm, peer, "Read-Host 'Peer waits for Stop All'");
        await StartAsync(vm, selected, "Read-Host 'Original command'");
        await UiTestHost.WaitForAsync(() => peer.PendingHostPrompt is not null && selected.PendingHostPrompt is not null);
        window.FindControl<MenuItem>("StopAllRunspacesMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var review = await FindReviewAsync(window);
        var original = selected.ReviewableExecution!;
        Assert.True(selected.Session.TryReplyToHostPrompt(selected.PendingHostPrompt!.Id, new HostPromptResponse.Line("first complete")));
        await UiTestHost.WaitForAsync(() => !selected.IsBusy && selected.ResultRows.Contains("first complete"));

        await StartAsync(vm, selected, "Read-Host 'Replacement command'");
        await UiTestHost.WaitForAsync(() => selected.PendingHostPrompt is not null && !ReferenceEquals(selected.ReviewableExecution, original));
        var replacement = selected.PendingHostPrompt!;
        await ConfirmAsync(review);
        await UiTestHost.WaitForAsync(() => !peer.IsBusy && !review.IsVisible);
        Assert.Equal("Execution stopped.", peer.StatusText);
        Assert.True(selected.IsBusy);
        Assert.Same(replacement, selected.PendingHostPrompt);
        Assert.True(selected.Session.TryReplyToHostPrompt(replacement.Id, new HostPromptResponse.Line("replacement completed")));
        await UiTestHost.WaitForAsync(() => !selected.IsBusy && selected.ResultRows.Contains("replacement completed"));
        Assert.NotEqual("Execution stopped.", selected.StatusText);
    }

    private static async Task StartAsync(MainWindowViewModel vm, RunspaceTabViewModel runspace, string script)
    {
        vm.SelectedRunspace = runspace;
        runspace.CommandText = script;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsBusy && runspace.ReviewableExecution is not null);
    }

    private static async Task<StopRunspacesWindow> FindReviewAsync(Window window)
    {
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<StopRunspacesWindow>().Any(dialog => dialog.IsVisible));
        return Assert.Single(window.OwnedWindows.OfType<StopRunspacesWindow>());
    }

    private static async Task ConfirmAsync(StopRunspacesWindow window)
    {
        var button = window.FindControl<Button>("ConfirmRunspaceStops")!;
        await UiTestHost.WaitForAsync(() => button.IsEffectivelyEnabled && button.Bounds.Width > 0);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }
}
