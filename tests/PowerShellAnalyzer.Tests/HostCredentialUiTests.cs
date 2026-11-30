using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class HostCredentialUiTests
{
    private const string SamplePassword = "headless-synthetic-only";

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CredentialCardAcceptsMaskedTypingAndReturnsFocusToTheRepl(bool readOnly)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var card = UiTestHost.FindRequiredDescendant<HostPromptCard>(window);
        var command = UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox");
        const string initialName = @"LAB\Initial.User";
        const string editedName = "Edited.User@lab.invalid";
        var request = readOnly
            ? $"""
               $Host.UI.PromptForCredential('Locked sign-in', 'Synthetic only', '{initialName}', '', [System.Management.Automation.PSCredentialTypes]::Default, [System.Management.Automation.PSCredentialUIOptions]::ReadOnlyUserName)
               """
            : $"Get-Credential -UserName '{initialName}' -Message 'Synthetic only'";

        Assert.True(command.Focus());
        runspace.CommandText = $"$credential = {request}; \"credential:$($credential.UserName)|length:$($credential.Password.Length)\"";
        PressEnter(window);
        await UiTestHost.WaitForAsync(() => card.IsVisible && card.IsKeyboardFocusWithin &&
            runspace.PendingHostPrompt?.Kind == HostPromptKind.Credential);
        var (username, password) = CredentialFields(card);
        Assert.Equal(initialName, username.Text);
        Assert.Equal(readOnly, username.IsReadOnly);
        Assert.True(password.IsFocused);
        if (!readOnly)
        {
            Assert.True(username.Focus());
            username.SelectAll();
            window.KeyTextInput(editedName);
            Assert.Equal(editedName, username.Text);
        }

        Assert.True(password.Focus());
        Assert.False(password.IsUndoEnabled);
        window.KeyTextInput(SamplePassword);
        Assert.Equal(SamplePassword.Length, password.Text?.Length ?? -1);
        password.SelectAll();
        Assert.False(password.CanCopy);
        Assert.False(password.CanCut);
        Assert.False(password.RevealPassword);

        var expectedName = readOnly ? initialName : editedName;
        PressEnter(window);
        await UiTestHost.WaitForAsync(() => !card.IsVisible && !runspace.IsBusy && command.IsFocused &&
            runspace.ConsoleTranscript.Contains($"credential:{expectedName}|length:{SamplePassword.Length}", StringComparison.Ordinal));
        Assert.Null(runspace.PendingHostPrompt);
        Assert.True(string.IsNullOrEmpty(password.Text));
        Assert.DoesNotContain(SamplePassword, runspace.ConsoleTranscript, StringComparison.Ordinal);

        runspace.CommandText = "Write-Host 'REPL ready after credential'";
        PressEnter(window);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy &&
            runspace.ConsoleEntries.Any(entry => entry.Text == "REPL ready after credential"));
    }

    [AvaloniaFact]
    public async Task SwitchingRunspacesClearsTheDraftAndCancelReturnsFocusToTheRepl()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var runspace = vm.SelectedRunspace!;
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var peer = vm.SelectedRunspace!;
        vm.SelectedRunspace = runspace;
        var card = UiTestHost.FindRequiredDescendant<HostPromptCard>(window);
        var command = UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox");
        var cancel = Assert.IsType<Button>(card.FindControl<Button>("HostPromptStop"));

        Assert.True(command.Focus());
        runspace.CommandText = "$null = Get-Credential; Write-Host 'must not continue'";
        PressEnter(window);
        await UiTestHost.WaitForAsync(() => card.IsVisible && card.IsKeyboardFocusWithin &&
            runspace.PendingHostPrompt?.Kind == HostPromptKind.Credential);
        var pending = runspace.PendingHostPrompt;
        var (username, password) = CredentialFields(card);
        Assert.True(string.IsNullOrEmpty(username.Text));
        Assert.True(username.IsFocused);
        window.KeyTextInput("Unsent.User");
        Assert.Equal("Unsent.User", username.Text);
        Assert.True(password.Focus());
        window.KeyTextInput(SamplePassword);
        Assert.Equal(SamplePassword.Length, password.Text?.Length ?? -1);

        vm.SelectedRunspace = peer;
        await UiTestHost.WaitForAsync(() => !card.IsVisible);
        Assert.Same(pending, runspace.PendingHostPrompt);
        Assert.True(command.Focus());
        peer.CommandText = "Write-Host 'peer ready while credential waits'";
        PressEnter(window);
        await UiTestHost.WaitForAsync(() => !peer.IsBusy &&
            peer.ConsoleEntries.Any(entry => entry.Text == "peer ready while credential waits"));

        vm.SelectedRunspace = runspace;
        await UiTestHost.WaitForAsync(() => card.IsVisible && cancel.Bounds.Width > 0);
        Assert.Same(pending, runspace.PendingHostPrompt);
        Assert.True(string.IsNullOrEmpty(username.Text));
        Assert.True(string.IsNullOrEmpty(password.Text));
        Assert.True(username.Focus());
        window.KeyTextInput("Cancel.User");
        Assert.True(password.Focus());
        window.KeyTextInput(SamplePassword);
        Assert.Equal(SamplePassword.Length, password.Text?.Length ?? -1);

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Render);
        var point = cancel.TranslatePoint(new Point(cancel.Bounds.Width / 2, cancel.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => !card.IsVisible && !runspace.IsBusy);
        Assert.Null(runspace.PendingHostPrompt);
        Assert.True(command.IsFocused, "Closing the credential prompt should restore the REPL command input.");
        Assert.Equal("Execution stopped.", runspace.StatusText);
        Assert.True(string.IsNullOrEmpty(username.Text));
        Assert.True(string.IsNullOrEmpty(password.Text));
        Assert.DoesNotContain(runspace.ConsoleEntries, entry => entry.Text == "must not continue");
        Assert.DoesNotContain(SamplePassword, runspace.ConsoleTranscript, StringComparison.Ordinal);
    }

    private static (TextBox Username, TextBox Password) CredentialFields(HostPromptCard card)
    {
        var fields = card.GetVisualDescendants().OfType<TextBox>().Where(box => box.IsEffectivelyVisible).ToArray();
        return (Assert.Single(fields, box => box.PasswordChar == default),
            Assert.Single(fields, box => box.PasswordChar != default));
    }

    private static void PressEnter(TopLevel window)
    {
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
    }
}
