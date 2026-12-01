using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class BreakpointManagerActivationUiTests
{
    [AvaloniaFact]
    public async Task FirstOpenFocusesTheFilterAndReopeningKeepsTheExistingView()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var owner = shell.Window;
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var (harbor, harborError) = await vm.AddNamedBreakpointAsync(runspace, BreakpointKind.Command, "Read-Harbor",
            VariableBreakpointAccess.Write, sourcePath: null);
        var (summit, summitError) = await vm.AddNamedBreakpointAsync(runspace, BreakpointKind.Command, "Read-Summit",
            VariableBreakpointAccess.Write, sourcePath: null);
        Assert.Null(harborError);
        Assert.Null(summitError);
        Assert.NotNull(harbor);
        Assert.NotNull(summit);
        var command = UiTestHost.FindRequiredDescendant<TextBox>(owner, "CommandBox");
        const string draft = "Write-Output 'unsubmitted workbench draft'";
        command.Text = draft;
        command.CaretIndex = draft.Length;
        owner.Activate();
        Assert.True(command.Focus());

        var manager = OpenManager(owner);
        var filter = manager.FindControl<TextBox>("BreakpointFilterInput")!;
        var grid = manager.FindControl<DataGrid>("BreakpointGrid")!;
        await UiTestHost.WaitForAsync(() => filter.IsFocused);
        Assert.Null(grid.SelectedItem);
        manager.KeyTextInput("Summit");
        Assert.Equal("Summit", filter.Text);
        Press(manager, Key.Down, PhysicalKey.ArrowDown);
        Assert.Same(summit, grid.SelectedItem);
        Assert.True(grid.IsKeyboardFocusWithin);
        Assert.Equal(draft, command.Text);

        owner.Activate();
        Assert.Same(manager, OpenManager(owner));
        Assert.Equal("Summit", filter.Text);
        Assert.Same(summit, grid.SelectedItem);
        Assert.Equal(draft, command.Text);
        Assert.Equal(2, runspace.Session.GetBreakpointSnapshot().Count);
    }

    [AvaloniaFact]
    public async Task InactiveOwnerDoesNotRequestFocusForANewManager()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var peer = new Window { Title = "Other active window", Content = new TextBox() };
        peer.Show();
        try
        {
            peer.Activate();
            Assert.True(((TextBox)peer.Content!).Focus());
            // The headless backend does not transfer top-level activation between independent windows.
            var platform = shell.Window.PlatformImpl!;
            Assert.IsType<Action>(platform.GetType().GetProperty("Deactivated")?.GetValue(platform))();
            Assert.False(shell.Window.IsActive);
            var manager = OpenManager(shell.Window);
            Assert.True(manager.IsVisible);
            Assert.False(manager.ShowActivated);
            Assert.False(manager.FindControl<TextBox>("BreakpointFilterInput")!.IsFocused);
            Assert.True(((TextBox)peer.Content!).IsFocused);
        }
        finally
        {
            peer.Close();
        }
    }

    private static BreakpointsWindow OpenManager(Window owner)
    {
        owner.FindControl<MenuItem>("BreakpointsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return Assert.Single(owner.OwnedWindows.OfType<BreakpointsWindow>());
    }

    private static void Press(Window window, Key key, PhysicalKey physicalKey)
    {
        window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
        window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
    }
}
