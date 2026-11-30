using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class HostPromptUiTests
{
    [AvaloniaFact]
    public async Task TextPromptStaysWithItsRunspaceAndPreservesCommandDraft()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 700;
        window.Height = 640;
        var vm = shell.ViewModel;
        var first = vm.SelectedRunspace!;
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var peer = vm.SelectedRunspace!;
        vm.SelectedRunspace = first;
        var (card, input, command) = Controls(window);
        var output = UiTestHost.FindRequiredDescendant<TabControl>(window, "ResultTabControl");
        await UiTestHost.WaitForAsync(() => window.ClientSize.Width == 700 && command.Bounds.Width > 0);
        Assert.False(card.IsVisible);
        var outputHeight = output.Bounds.Height;

        const string script = "'before prompt'; $answer = Read-Host -Prompt 'Name this report'; \"received:$answer\"";
        Assert.True(command.Focus());
        first.CommandText = script;
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => card.IsVisible && input.IsFocused && first.PendingHostPrompt?.Title == "Name this report");
        var pending = first.PendingHostPrompt;
        Assert.True(first.IsBusy);
        Assert.Contains("before prompt", first.ConsoleTranscript, StringComparison.Ordinal);
        Assert.DoesNotContain(first.ConsoleEntries, entry => entry.Text.StartsWith("received:", StringComparison.Ordinal));
        Assert.True(card.Bounds.Width > 215);
        Assert.True(card.Bounds.Height < 100);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "host-text-input-700.png", shell.ContentRoot)));

        first.CommandText = "# keep this next command";
        vm.SelectedRunspace = peer;
        await UiTestHost.WaitForAsync(() => !card.IsVisible);
        Assert.Same(pending, first.PendingHostPrompt);
        Assert.Contains(window.GetVisualDescendants().OfType<PathIcon>(), icon => icon.IsEffectivelyVisible &&
            AutomationProperties.GetName(icon) == "Waiting for PowerShell input");
        Assert.True(command.Focus());
        peer.CommandText = "'peer remains responsive'";
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !peer.IsBusy && peer.ConsoleTranscript.Contains("peer remains responsive", StringComparison.Ordinal));

        vm.SelectedRunspace = first;
        await UiTestHost.WaitForAsync(() => card.IsVisible && command.Text == "# keep this next command");
        Assert.True(input.Focus());
        window.KeyTextInput("night shift");
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !first.IsBusy && !card.IsVisible && first.ConsoleTranscript.Contains("received:night shift", StringComparison.Ordinal));
        Assert.Equal("# keep this next command", first.CommandText);
        Assert.Equal(string.Empty, input.Text);
        Assert.Null(first.PendingHostPrompt);
        await UiTestHost.WaitForAsync(() => Math.Abs(output.Bounds.Height - outputHeight) < 1);
    }

    [AvaloniaTheory]
    [InlineData(PhysicalKey.Enter)]
    [InlineData(PhysicalKey.NumPadEnter)]
    public async Task HeldEnterCannotAnswerThePromptItLaunchedOrTheNextPrompt(PhysicalKey enterKey)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var (card, input, command) = Controls(window);
        var send = card.FindControl<Button>("HostPromptSend")!;

        Assert.True(command.Focus());
        runspace.CommandText = "$a = Read-Host -Prompt 'First answer'; $b = Read-Host -Prompt 'Second answer'; \"answers:$a/$b\"";
        window.KeyPress(Key.Enter, RawInputModifiers.None, enterKey, null);
        await UiTestHost.WaitForAsync(() => input.IsFocused && runspace.PendingHostPrompt?.Title == "First answer");

        window.KeyPress(Key.Enter, RawInputModifiers.None, enterKey, null);
        Assert.True(send.IsEnabled);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, enterKey, null);
        Assert.True(send.IsEnabled);

        window.KeyTextInput("first");
        window.KeyPress(Key.Enter, RawInputModifiers.None, enterKey, null);
        await UiTestHost.WaitForAsync(() => input.IsFocused && runspace.PendingHostPrompt?.Title == "Second answer");

        window.KeyPress(Key.Enter, RawInputModifiers.None, enterKey, null);
        Assert.True(send.IsEnabled);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, enterKey, null);
        Assert.True(send.IsEnabled);

        window.KeyTextInput("second");
        Press(window, Key.Enter, enterKey);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !card.IsVisible &&
            runspace.ConsoleTranscript.Contains("answers:first/second", StringComparison.Ordinal));
    }

    [AvaloniaTheory]
    [InlineData(-1)]
    [InlineData(0)]
    public async Task ChoiceRequiresDeliberateSelectionAndASeparatePromptCanBeStopped(int suggested)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var (card, _, command) = Controls(window);
        var choices = card.FindControl<ComboBox>("HostPromptChoices")!;
        var send = card.FindControl<Button>("HostPromptSend")!;
        var stop = card.FindControl<Button>("HostPromptStop")!;
        var script = "$a = $Host.UI.PromptForChoice('Publish report', 'Confirm this draft', [System.Management.Automation.Host.ChoiceDescription[]]@('&Yes', '&No'), DEFAULT); \"selected:$a\"; $b = Read-Host -Prompt 'Wait or stop'; 'must not run'"
            .Replace("DEFAULT", suggested.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.True(command.Focus());
        runspace.CommandText = script;
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => card.IsVisible && choices.IsFocused && runspace.PendingHostPrompt?.Kind == HostPromptKind.Choice);
        Assert.Equal(-1, choices.SelectedIndex);
        Assert.Equal(suggested == -1 ? "Select an option" : "Default: Yes", choices.PlaceholderText);
        Assert.False(send.IsEnabled);
        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.True(choices.IsDropDownOpen);
        Assert.Equal(-1, choices.SelectedIndex);
        Assert.Equal(HostPromptKind.Choice, runspace.PendingHostPrompt?.Kind);
        Assert.True(runspace.IsBusy);
        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.False(choices.IsDropDownOpen);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(1, choices.SelectedIndex);
        Assert.True(send.IsEnabled);
        if (suggested == 0)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "host-confirmation-choice.png", shell.ContentRoot)));
        }
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => runspace.PendingHostPrompt?.Title == "Wait or stop");
        Assert.Contains("selected:1", runspace.ConsoleTranscript, StringComparison.Ordinal);
        Click(window, stop);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !card.IsVisible);
        Assert.Equal("Execution stopped.", runspace.StatusText);
        Assert.DoesNotContain(runspace.ConsoleEntries, entry => entry.Text == "must not run");
    }

    [AvaloniaFact]
    public async Task MaskedInputCannotBeCopiedAndIsClearedAfterSubmit()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var (card, input, command) = Controls(window);
        Assert.True(command.Focus());
        runspace.CommandText = "$secret = Read-Host -MaskInput -Prompt 'Synthetic token'; \"length:$($secret.Length)\"";
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => input.IsFocused && runspace.PendingHostPrompt?.Kind == HostPromptKind.SecureText);
        Assert.NotEqual(default, input.PasswordChar);
        Assert.False(input.IsUndoEnabled);
        const string sample = "for-testing-only";
        window.KeyTextInput(sample);
        input.SelectAll();
        Assert.False(input.CanCopy);
        Assert.False(input.CanCut);
        Assert.False(input.RevealPassword);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "host-masked-input.png", shell.ContentRoot)));
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !card.IsVisible && !runspace.IsBusy && runspace.ConsoleTranscript.Contains($"length:{sample.Length}", StringComparison.Ordinal));
        Assert.Equal(string.Empty, input.Text);
        Assert.DoesNotContain(sample, runspace.ConsoleTranscript, StringComparison.Ordinal);
        Assert.True(command.IsFocused);
    }

    private static (HostPromptCard Card, TextBox Input, TextBox Command) Controls(Window window)
    {
        var card = UiTestHost.FindRequiredDescendant<HostPromptCard>(window);
        return (card, card.FindControl<TextBox>("HostPromptInput")!,
            UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox"));
    }

    private static void Press(TopLevel window, Key key, PhysicalKey physical)
    {
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        window.KeyRelease(key, RawInputModifiers.None, physical, null);
    }

    private static void Click(TopLevel window, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }
}
