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
    public async Task RawKeyReleaseCannotAnswerFromAnotherRunspaceAndConsumesTheFocusedShortcut()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 860;
        var owner = vm.SelectedRunspace!;
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var peer = vm.SelectedRunspace!;
        vm.SelectedRunspace = owner;
        var (card, input, command) = Controls(window);
        var raw = card.FindControl<Border>("HostRawKeyInput")!;
        var inspector = window.FindControl<Control>("InspectorPane")!;
        Assert.True(command.Focus());
        owner.CommandText = "$key = $Host.UI.RawUI.ReadKey('IncludeKeyUp,NoEcho'); \"key:$($key.VirtualKeyCode):$($key.KeyDown)\"";
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => raw.IsFocused && owner.PendingHostPrompt?.Kind == HostPromptKind.RawKey);
        var pending = owner.PendingHostPrompt;
        Assert.False(input.IsEffectivelyVisible);
        Assert.False(card.FindControl<Button>("HostPromptSend")!.IsEffectivelyVisible);
        Assert.True(inspector.IsVisible);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "host-raw-key.png", shell.ContentRoot)));

        var execution = owner.LatestExecutionRequestId;
        window.KeyPress(Key.F4, RawInputModifiers.None, PhysicalKey.F4, null);
        Assert.Same(pending, owner.PendingHostPrompt);
        Assert.True(inspector.IsVisible);
        owner.CommandText = "# untouched command draft";
        vm.SelectedRunspace = peer;
        window.KeyPress(Key.F4, RawInputModifiers.None, PhysicalKey.F4, null);
        Assert.True(inspector.IsVisible);
        window.KeyRelease(Key.F4, RawInputModifiers.None, PhysicalKey.F4, null);
        Assert.Same(pending, owner.PendingHostPrompt);
        peer.CommandText = "'other runspace remains active'";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !peer.IsBusy && peer.ResultRows.Contains("other runspace remains active"));

        vm.SelectedRunspace = owner;
        await UiTestHost.WaitForAsync(() => raw.IsEffectivelyVisible && raw.Bounds.Width > 0);
        Click(window, raw);
        Assert.True(raw.IsFocused);
        Press(window, Key.F4, PhysicalKey.F4);
        await UiTestHost.WaitForAsync(() => !owner.IsBusy && owner.ResultRows.Contains("key:115:False"));
        Assert.True(inspector.IsVisible);
        Assert.Equal(execution, owner.LatestExecutionRequestId);
        Assert.Equal("# untouched command draft", command.Text);
        Press(window, Key.F4, PhysicalKey.F4);
        Assert.False(inspector.IsVisible);
        Press(window, Key.F4, PhysicalKey.F4);
        Assert.True(inspector.IsVisible);
    }

    [AvaloniaFact]
    public async Task RawKeyDoesNotReuseHeldInputAndReportsTheLayoutSymbol()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var (card, _, command) = Controls(window);
        var raw = card.FindControl<Border>("HostRawKeyInput")!;
        Assert.True(command.Focus());
        runspace.CommandText = """
            $first = $Host.UI.RawUI.ReadKey('IncludeKeyDown,NoEcho')
            $second = $Host.UI.RawUI.ReadKey('IncludeKeyDown,NoEcho')
            "$($first.VirtualKeyCode)/$([int]$first.Character)/$([int]$first.ControlKeyState)/$($second.VirtualKeyCode)"
            """;
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => raw.IsFocused && runspace.PendingHostPrompt?.Kind == HostPromptKind.RawKey);
        var first = runspace.PendingHostPrompt;
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.Same(first, runspace.PendingHostPrompt);
        window.KeyPress(Key.LeftShift, RawInputModifiers.Shift, PhysicalKey.ShiftLeft, null);
        Assert.Same(first, runspace.PendingHostPrompt);
        window.KeyPress(Key.A, RawInputModifiers.Shift, PhysicalKey.A, "\u00e9");
        await UiTestHost.WaitForAsync(() => raw.IsFocused && runspace.PendingHostPrompt is { } next && !ReferenceEquals(first, next));
        var second = runspace.PendingHostPrompt;
        window.KeyPress(Key.A, RawInputModifiers.Shift, PhysicalKey.A, "\u00e9");
        window.KeyRelease(Key.A, RawInputModifiers.Shift, PhysicalKey.A, "\u00e9");
        window.KeyRelease(Key.LeftShift, RawInputModifiers.None, PhysicalKey.ShiftLeft, null);
        Assert.Same(second, runspace.PendingHostPrompt);
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !card.IsVisible && !runspace.IsBusy && runspace.ResultRows.Contains("65/233/16/13"));
        Assert.DoesNotContain("\u00e9", runspace.ConsoleTranscript, StringComparison.Ordinal);
        Assert.Equal(string.Empty, command.Text);
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RawKeyHonorsCtrlCAndKeepsTheWorkbenchStopShortcut(bool allowCtrlC, bool stopShortcut)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var (card, _, command) = Controls(window);
        var raw = card.FindControl<Border>("HostRawKeyInput")!;
        Assert.True(command.Focus());
        var options = allowCtrlC ? "IncludeKeyDown,NoEcho,AllowCtrlC" : "IncludeKeyDown,NoEcho";
        runspace.CommandText = $"$key = $Host.UI.RawUI.ReadKey('{options}'); \"answer:$($key.VirtualKeyCode)/$([int]$key.Character)/$([int]$key.ControlKeyState)\"";
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => raw.IsFocused && runspace.PendingHostPrompt?.Kind == HostPromptKind.RawKey);
        if (stopShortcut)
            Press(window, Key.F5, PhysicalKey.F5, RawInputModifiers.Shift);
        else
        {
            window.KeyPress(Key.RightCtrl, RawInputModifiers.Control, PhysicalKey.ControlRight, null);
            Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Control);
            window.KeyRelease(Key.RightCtrl, RawInputModifiers.None, PhysicalKey.ControlRight, null);
        }
        await UiTestHost.WaitForAsync(() => !card.IsVisible && !runspace.IsBusy);
        if (allowCtrlC && !stopShortcut) Assert.Equal("answer:67/3/4", Assert.Single(runspace.ResultRows));
        else
        {
            Assert.Empty(runspace.ResultRows);
            Assert.Equal("Execution stopped.", runspace.StatusText);
        }
    }

    [AvaloniaFact]
    public async Task MultipleChoiceDraftSurvivesASwitchAndHeldEnterDoesNotAnswer()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 860;
        window.Height = 680;
        var first = vm.SelectedRunspace!;
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var peer = vm.SelectedRunspace!;
        vm.SelectedRunspace = first;
        var (card, _, command) = Controls(window);
        var fields = card.FindControl<StackPanel>("HostMultipleChoiceFields")!;
        var send = card.FindControl<Button>("HostPromptSend")!;
        var count = card.FindControl<TextBlock>("HostMultipleChoiceCount")!;
        Assert.True(command.Focus());
        first.CommandText = HostPromptIntegrationTests.MultipleChoiceScript;
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => first.PendingHostPrompt?.Kind == HostPromptKind.MultipleChoice &&
            fields.Children.Count == 3 && Checks()[0].IsFocused);
        var prompt = first.PendingHostPrompt;
        Assert.Equal([true, false, true], Checks().Select(row => row.IsChecked == true));
        Assert.Equal("XML & metadata", AutomationProperties.GetName(Checks()[1]));
        Assert.Equal("Include the captured XML", AutomationProperties.GetHelpText(Checks()[1]));
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.True(Checks()[0].IsFocused);
        Assert.Same(prompt, first.PendingHostPrompt);

        Press(window, Key.Space, PhysicalKey.Space);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.True(Checks()[1].IsFocused);
        Press(window, Key.Space, PhysicalKey.Space);
        Assert.Equal([false, true, true], Checks().Select(row => row.IsChecked == true));
        Assert.Equal("2 of 3 selected", count.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "host-multiple-choice.png", shell.ContentRoot)));
        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.True(send.IsFocused);
        Assert.Same(prompt, first.PendingHostPrompt);

        first.CommandText = "# keep this draft";
        vm.SelectedRunspace = peer;
        await UiTestHost.WaitForAsync(() => !card.IsVisible);
        peer.CommandText = "'independent result'";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !peer.IsBusy && peer.ResultRows.Contains("independent result"));
        vm.SelectedRunspace = first;
        await UiTestHost.WaitForAsync(() => card.IsVisible && command.Text == "# keep this draft" && send.Bounds.Width > 0);
        Assert.Equal([false, true, true], Checks().Select(row => row.IsChecked == true));
        Click(window, send);
        await UiTestHost.WaitForAsync(() => !card.IsVisible && !first.IsBusy && first.ResultRows.Contains("selected:2,1"));
        Assert.Equal("# keep this draft", command.Text);

        CheckBox[] Checks() => fields.Children.OfType<CheckBox>().ToArray();
    }

    [AvaloniaTheory]
    [InlineData(RawInputModifiers.Control)]
    [InlineData(RawInputModifiers.Meta)]
    public async Task MultipleChoiceCanScrollClearDefaultsReturnNoItemsAndCancel(RawInputModifiers sendModifier)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 800;
        var runspace = vm.SelectedRunspace!;
        var (card, _, command) = Controls(window);
        var fields = card.FindControl<StackPanel>("HostMultipleChoiceFields")!;
        var scroll = card.FindControl<ScrollViewer>("HostMultipleChoiceScroll")!;
        var defaults = card.FindControl<Button>("HostMultipleChoiceDefaults")!;
        var clear = card.FindControl<Button>("HostMultipleChoiceClear")!;
        var cancel = card.FindControl<Button>("HostPromptStop")!;
        var status = card.FindControl<TextBlock>("HostMultipleChoiceCount")!;
        var output = UiTestHost.FindRequiredDescendant<TabControl>(window, "ResultTabControl");
        await UiTestHost.WaitForAsync(() => window.Bounds.Width == 800 && output.Bounds.Height > 0);
        var originalOutputHeight = output.Bounds.Height;
        const string script = """
            $choices = [System.Management.Automation.Host.ChoiceDescription[]]@(1..24 | ForEach-Object { "Section $_" })
            $picked = @($Host.UI.PromptForChoice('Select sections', 'Choose any number of sections.', $choices, [int[]](23,4)))
            "count:$($picked.Count)"
            """;
        command.Focus();
        runspace.CommandText = script;
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => fields.Children.Count == 24 && Check(0).IsFocused && scroll.Viewport.Height > 0);
        Assert.InRange(scroll.Bounds.Height, 85, 116);
        Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
        Assert.Equal("2 of 24 selected", status.Text);
        Press(window, Key.End, PhysicalKey.End);
        await UiTestHost.WaitForAsync(() => Check(23).IsFocused && scroll.Offset.Y > 0);
        Press(window, Key.Space, PhysicalKey.Space);
        Assert.Equal("1 of 24 selected", status.Text);
        Click(window, defaults);
        Assert.True(Check(23).IsChecked);
        Assert.True(Check(0).IsFocused);
        Click(window, clear);
        Assert.Equal("0 of 24 selected", status.Text);
        Assert.All(fields.Children.OfType<CheckBox>(), box => Assert.False(box.IsChecked));
        Press(window, Key.Enter, PhysicalKey.Enter, sendModifier);
        await UiTestHost.WaitForAsync(() => !card.IsVisible && !runspace.IsBusy && runspace.ResultRows.Contains("count:0"));
        await UiTestHost.WaitForAsync(() => Math.Abs(output.Bounds.Height - originalOutputHeight) < 1);

        command.Focus();
        runspace.CommandText = script;
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => card.IsVisible && Check(0).IsFocused && status.Text == "2 of 24 selected");
        Click(window, cancel);
        await UiTestHost.WaitForAsync(() => !card.IsVisible && !runspace.IsBusy && runspace.StatusText == "Execution stopped.");
        Assert.Empty(runspace.ResultRows);

        CheckBox Check(int index) => Assert.IsType<CheckBox>(fields.Children[index]);
    }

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

    private static void Press(TopLevel window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }

    private static void Click(TopLevel window, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }
}
