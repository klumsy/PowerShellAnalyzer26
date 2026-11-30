using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class CommandSignatureHelpUiTests
{
    [AvaloniaFact]
    public async Task ShowsParameterDetailsAtTheCaretWithoutExecutingTheDraft()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (commandBox, popup, card, _) = GetControls(shell.Window);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        const string draft = "Get-Process -Id 123";
        SetDraft(commandBox, draft);

        RequestSignature(shell.Window);
        await UiTestHost.WaitForAsync(() => popup.IsOpen && card.Bounds.Height > 0);

        Assert.True(popup.IsUsingOverlayLayer);
        Assert.Equal("Get-Process", card.FindControl<TextBlock>("SignatureCommandName")!.Text);
        var activeParameter = card.FindControl<TextBlock>("SignatureActiveParameter")!;
        Assert.Equal("-Id", activeParameter.Text);
        Assert.True(activeParameter.Bounds.Height > 0);
        Assert.Equal(draft, runspace.CommandText);
        Assert.Equal(draft.Length, commandBox.CaretIndex);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
        Assert.True(commandBox.IsFocused);
        AssertPopupFits(card, shell.Window);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "repl-signature-help.png", shell.ContentRoot)));

        shell.Window.Width = 720;
        await UiTestHost.WaitForAsync(() => shell.Window.ClientSize.Width == 720 && popup.IsOpen);
        AssertPopupFits(card, shell.Window);
        commandBox.CaretIndex = 0;
        Assert.False(popup.IsOpen);
    }

    [AvaloniaFact]
    public async Task BrowsesSetsAndSwitchesBackToCompletionWithoutChangingDraft()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (commandBox, popup, card, completion) = GetControls(shell.Window);
        await UiTestHost.WaitForAsync(() => shell.ViewModel.SelectedRunspace!.ProviderItems.Count > 0);
        const string draft = "Get-Process ";
        SetDraft(commandBox, draft);

        RequestSignature(shell.Window);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        var model = Assert.IsType<CommandSignatureViewModel>(card.DataContext);
        Assert.True(model.HasMultipleSets);
        var startingSet = model.SelectedIndex;
        var forward = model.NextSetCommand.CanExecute(null);
        var nextKey = forward ? Key.PageDown : Key.PageUp;
        var nextPhysicalKey = forward ? PhysicalKey.PageDown : PhysicalKey.PageUp;
        var previousKey = forward ? Key.PageUp : Key.PageDown;
        var previousPhysicalKey = forward ? PhysicalKey.PageUp : PhysicalKey.PageDown;
        shell.Window.KeyPress(nextKey, RawInputModifiers.None, nextPhysicalKey, null);
        Assert.Equal(startingSet + (forward ? 1 : -1), model.SelectedIndex);
        shell.Window.KeyPress(previousKey, RawInputModifiers.None, previousPhysicalKey, null);
        Assert.Equal(startingSet, model.SelectedIndex);

        shell.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.False(popup.IsOpen);
        Assert.False(completion.IsOpen);
        Assert.Equal(draft, commandBox.Text);

        RequestSignature(shell.Window);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => completion.IsOpen);
        Assert.False(popup.IsOpen);
        Assert.Equal(draft, commandBox.Text);
        Assert.True(commandBox.IsFocused);
    }

    [AvaloniaFact]
    public async Task SwitchingRunspacesClosesThePreviousRunspaceSignature()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var first = Assert.Single(shell.ViewModel.Runspaces);
        await shell.ViewModel.NewRunspaceCommand.ExecuteAsync(null);
        var second = Assert.Single(shell.ViewModel.Runspaces, runspace => !ReferenceEquals(runspace, first));
        shell.ViewModel.SelectedRunspace = first;
        var (commandBox, popup, card, _) = GetControls(shell.Window);
        SetDraft(commandBox, "Get-Process -Id 123");
        RequestSignature(shell.Window);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);

        shell.ViewModel.SelectedRunspace = second;
        Assert.False(popup.IsOpen);
        Assert.Null(card.DataContext);
        await UiTestHost.WaitForAsync(() => commandBox.Text == second.CommandText);
        SetDraft(commandBox, "Write-Output -InputObject 456");
        RequestSignature(shell.Window);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.Equal("Write-Output", Assert.IsType<CommandSignatureViewModel>(card.DataContext).CommandName);
        Assert.Equal("Get-Process -Id 123", first.CommandText);
        Assert.DoesNotContain(second.TranscriptBlocks, block => block.HasCommandText);
    }

    private static (TextBox CommandBox, Popup Popup, CommandSignatureCard Card, Popup Completion) GetControls(Window window)
    {
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        return (workspace.FindControl<TextBox>("CommandBox")!, workspace.FindControl<Popup>("CommandSignaturePopup")!,
            workspace.FindControl<CommandSignatureCard>("ReplSignatureCard")!, workspace.FindControl<Popup>("CommandSuggestionPopup")!);
    }

    private static void SetDraft(TextBox commandBox, string text)
    {
        commandBox.Focus();
        commandBox.Text = text;
        commandBox.CaretIndex = text.Length;
    }

    private static void RequestSignature(Window window) =>
        window.KeyPress(Key.Space, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.Space, null);

    private static void AssertPopupFits(Control card, Window window)
    {
        var origin = card.TranslatePoint(default, window);
        Assert.NotNull(origin);
        Assert.InRange(origin.Value.X, 0, window.ClientSize.Width - card.Bounds.Width);
        Assert.InRange(origin.Value.Y, 0, window.ClientSize.Height - card.Bounds.Height);
    }
}
