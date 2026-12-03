using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class LongHostChoiceUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SearchablePromptVirtualizesAndReturnsExactChoicesAfterRunspaceSwitch(bool multiple)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var first = owner.SelectedRunspace!;
        await owner.NewRunspaceCommand.ExecuteAsync(null);
        var peer = owner.SelectedRunspace!;
        owner.SelectedRunspace = first;
        var card = UiTestHost.FindRequiredDescendant<HostPromptCard>(window);
        var filter = card.FindControl<TextBox>("HostChoiceSearchQuery")!;
        var list = card.FindControl<ListBox>("HostChoiceSearchResults")!;
        var send = card.FindControl<Button>("HostPromptSend")!;
        var stop = card.FindControl<Button>("HostPromptStop")!;
        var status = card.FindControl<TextBlock>("HostChoiceSearchStatus")!;
        var output = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!.FindControl<TabControl>("ResultTabControl")!;
        var args = multiple ? "[int[]](3,0)" : "0";
        first.CommandText = HostPromptIntegrationTests.LongChoiceFixture + "\n" +
            "$answer = @($Host.UI.PromptForChoice('Station survey', 'Choose stations.', $choices, " + args + ")); 'picked:' + ($answer -join ',')";
        await owner.RunCommandCommand.ExecuteAsync(null);
        var kind = multiple ? HostPromptKind.MultipleChoice : HostPromptKind.Choice;
        await UiTestHost.WaitForAsync(() => first.PendingHostPrompt?.Kind == kind && filter.IsFocused &&
            list.GetVisualDescendants().OfType<ListBoxItem>().Any(row => row.Bounds.Height > 0));
        Assert.Equal(512, list.Items.Count);
        Assert.InRange(list.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 32);
        Assert.InRange(list.Bounds.Height, 44, 96);
        Assert.True(output.Bounds.Height > 32, $"Output {output.Bounds.Height:0.#} DIP, prompt {card.Bounds.Height:0.#} DIP.");
        Assert.True(stop.IsEffectivelyVisible && stop.IsEffectivelyEnabled);
        var request = first.PendingHostPrompt;
        Assert.Equal(multiple, send.IsEnabled);
        if (!multiple)
        {
            Assert.Equal("Suggested: Station 001", status.Text);
            Press(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
            Assert.Same(request, first.PendingHostPrompt);
        }

        window.KeyTextInput("outer relay");
        await UiTestHost.WaitForAsync(() => list.Items.Count == 1 &&
            ToolTip.GetTip(status) is string description && description.Contains("1 of 512 shown", StringComparison.Ordinal));
        Assert.Equal(511, Assert.IsType<HostChoiceSearchRow>(list.Items[0]).Index);
        Press(Key.Down, PhysicalKey.ArrowDown);
        await UiTestHost.WaitForAsync(() => list.IsKeyboardFocusWithin);
        if (multiple)
        {
            Press(Key.Space, PhysicalKey.Space);
            Assert.Equal("3 picked / 2 hidden", status.Text);
        }
        else
        {
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.True(send.IsFocused);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Same(request, first.PendingHostPrompt);
        }
        Assert.True(Assert.IsType<HostChoiceSearchRow>(list.Items[0]).IsPicked);
        Assert.True(first.IsBusy);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, $"host-searchable-choices-{(multiple ? "multiple" : "single")}.png", shell.ContentRoot)));

        first.CommandText = "# unsent next command";
        owner.SelectedRunspace = peer;
        await UiTestHost.WaitForAsync(() => !card.IsEffectivelyVisible);
        peer.CommandText = "'separate session'";
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !peer.IsBusy && peer.ResultRows.Contains("separate session"));
        owner.SelectedRunspace = first;
        await UiTestHost.WaitForAsync(() => filter.IsEffectivelyVisible && filter.Text == "outer relay" && list.Items.Count == 1 && send.IsEnabled);
        Assert.True(Assert.IsType<HostChoiceSearchRow>(list.Items[0]).IsPicked);
        Assert.Same(request, first.PendingHostPrompt);
        Assert.True(filter.Focus());
        Press(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
        var expected = multiple ? "picked:3,0,511" : "picked:511";
        await UiTestHost.WaitForAsync(() => !first.IsBusy && first.ResultRows.Contains(expected));
        Assert.Equal("# unsent next command", first.CommandText);

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }
}
