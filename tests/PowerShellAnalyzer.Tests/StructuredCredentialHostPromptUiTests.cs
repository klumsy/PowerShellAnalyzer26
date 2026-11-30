using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class StructuredCredentialHostPromptUiTests
{
    private const string Label = "Service account";
    private const string SamplePassword = "headless-structured-credential-synthetic-only";

    [AvaloniaFact]
    public async Task MixedPromptFitsNarrowWindowAndEnterNavigatesWithoutExposingPassword()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 700;
        window.Height = 650;
        await UiTestHost.WaitForAsync(() => window.ClientSize == new Size(700, 650));
        var runspace = shell.ViewModel.SelectedRunspace!;
        var (card, command, send) = Controls(window);
        Assert.True(command.Focus());
        runspace.CommandText = PromptScript("""
            Add-PromptField 'Report' 'Report title' ([string])
            Add-PromptField 'Account' 'Service account' ([pscredential])
            $fields[1].HelpMessage = 'Use a synthetic service account.'
            Add-PromptField 'Retries' 'Retry count' ([int])
            """, """
            Write-Host "submitted:$($answer.Report)|$($answer.Account.GetType().Name):$($answer.Account.UserName)|length:$($answer.Account.Password.Length)|$($answer.Retries.GetType().Name):$($answer.Retries)"
            $answer.Account.Password.Dispose()
            """);
        Enter(window);
        var pending = await WaitForPromptAsync(shell, card);
        Assert.Equal(new[] { HostPromptFieldKind.Text, HostPromptFieldKind.Credential, HostPromptFieldKind.Int32 },
            pending.Fields.Select(field => field.Kind));
        var title = UiTestHost.FindRequiredDescendant<TextBox>(card, "HostPromptFieldInput0");
        var (userName, password) = CredentialFields(card, 1, Label);
        var retries = UiTestHost.FindRequiredDescendant<TextBox>(card, "HostPromptFieldInput2");
        var stop = Assert.IsType<Button>(card.FindControl<Button>("HostPromptStop"));
        var viewport = Assert.IsType<ScrollContentPresenter>(password.FindAncestorOfType<ScrollContentPresenter>());
        Assert.Same(viewport, userName.FindAncestorOfType<ScrollContentPresenter>());
        await UiTestHost.WaitForAsync(() => password.Bounds.Width > 0 && userName.Bounds.Width > 0 && viewport.Bounds.Width > 0);
        var fieldArea = BoundsInWindow(viewport, window);
        foreach (var field in new[] { userName, password })
        {
            var bounds = BoundsInWindow(field, window);
            Assert.True(bounds.Left >= fieldArea.Left && bounds.Right <= fieldArea.Right, $"{field.Name}: {bounds}");
        }
        Assert.False(BoundsInWindow(userName, window).Intersects(BoundsInWindow(password, window)));
        foreach (var control in new Control[] { command, send, stop })
        {
            var bounds = BoundsInWindow(control, window);
            Assert.True(bounds.Width > 0 && bounds.Height > 0 && new Rect(window.ClientSize).Contains(bounds));
            Assert.False(fieldArea.Intersects(bounds));
        }

        Assert.True(title.IsFocused);
        window.KeyTextInput("Night shift");
        Enter(window);
        Assert.True(userName.IsFocused);
        Assert.Equal(default, userName.PasswordChar);
        window.KeyTextInput(@"LAB\Service.User");
        Enter(window);
        Assert.True(password.IsFocused);
        Assert.Same(pending, runspace.PendingHostPrompt);
        await UiTestHost.WaitForAsync(() => BoundsInWindow(viewport, window).Contains(BoundsInWindow(password, window).Center));

        window.KeyTextInput(SamplePassword);
        await AssertPasswordProtectedAsync(window, card, password);
        Assert.DoesNotContain(SamplePassword, runspace.ConsoleTranscript, StringComparison.Ordinal);
        Enter(window);
        Assert.True(retries.IsFocused);
        Assert.Same(pending, runspace.PendingHostPrompt);
        window.KeyTextInput("17");
        Enter(window);
        Assert.True(send.IsFocused);
        Assert.Same(pending, runspace.PendingHostPrompt);
        Enter(window);

        await UiTestHost.WaitForAsync(() => runspace.PendingHostPrompt is null && !runspace.IsBusy && !card.IsVisible && command.IsFocused);
        Assert.Contains(runspace.ConsoleEntries, entry =>
            entry.Text == $"submitted:Night shift|PSCredential:LAB\\Service.User|length:{SamplePassword.Length}|Int32:17");
        Assert.True(string.IsNullOrEmpty(password.Text));
        Assert.DoesNotContain(SamplePassword, runspace.ConsoleTranscript, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task SwitchingCredentialModesClearsTypedDraftAndKeepsDefaultPrivate()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var (card, command, send) = Controls(window);
        Assert.True(command.Focus());
        runspace.CommandText = PromptScript("""
            Add-PromptField 'Account' 'Service account' ([pscredential])
            $fields[0].IsMandatory = $false
            $defaultName = 'Private' + '.User@lab.invalid'
            $defaultPassword = ConvertTo-SecureString ('z' * 13) -AsPlainText -Force
            $fields[0].DefaultValue = [psobject]::AsPSObject([pscredential]::new($defaultName, $defaultPassword))
            Add-PromptField 'Backup' 'Backup account' ([pscredential])
            $fields[1].IsMandatory = $false
            """, """
            $defaultPassword.Dispose()
            Write-Host "default name matches:$($answer.Account.UserName -ceq $defaultName)|length:$($answer.Account.Password.Length)|backup supplied:$($answer.ContainsKey('Backup'))"
            $answer.Account.Password.Dispose()
            """);
        Enter(window);
        var pending = await WaitForPromptAsync(shell, card);
        Assert.True(pending.Fields[0].HasDefault);
        var (userName, password) = CredentialFields(card, 0, Label);
        var (backupName, backupPassword) = CredentialFields(card, 1, "Backup account");
        var mode = Field<ComboBox>(card, "HostPromptFieldChoice0", $"{Label} response mode");
        var backupMode = Field<ComboBox>(card, "HostPromptFieldChoice1", "Backup account response mode");
        Assert.Equal(new[] { "Enter value", "Use default" }, mode.Items.Cast<string>());
        Assert.Equal(new[] { "Enter value", "Omit" }, backupMode.Items.Cast<string>());
        Assert.True(mode.IsFocused);
        AssertCredentialEmpty(userName, password);
        AssertCardTextExcludes(card, "Private.User@lab.invalid");
        AssertCardTextExcludes(card, new string('z', 13));

        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.True(userName.IsFocused);
        window.KeyTextInput("Draft.User@lab.invalid");
        Enter(window);
        Assert.True(password.IsFocused);
        window.KeyTextInput(SamplePassword);
        Assert.Equal(SamplePassword.Length, password.Text?.Length);
        Assert.True(mode.Focus());
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal("Use default", mode.SelectedItem);
        Assert.False(userName.IsEffectivelyVisible);
        Assert.False(password.IsEffectivelyVisible);
        AssertCredentialEmpty(userName, password);
        AssertCardTextExcludes(card, "Private.User@lab.invalid");
        AssertCardTextExcludes(card, new string('z', 13));

        Press(window, Key.Up, PhysicalKey.ArrowUp);
        Assert.Equal("Enter value", mode.SelectedItem);
        Assert.True(userName.IsEffectivelyVisible);
        Assert.True(password.IsEffectivelyVisible);
        AssertCredentialEmpty(userName, password);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.True(backupMode.IsFocused);
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.True(backupName.IsFocused);
        window.KeyTextInput("Backup.User");
        Enter(window);
        Assert.True(backupPassword.IsFocused);
        window.KeyTextInput(SamplePassword);
        Assert.Equal(SamplePassword.Length, backupPassword.Text?.Length);
        Assert.True(backupMode.Focus());
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal("Omit", backupMode.SelectedItem);
        Assert.False(backupName.IsEffectivelyVisible);
        Assert.False(backupPassword.IsEffectivelyVisible);
        AssertCredentialEmpty(backupName, backupPassword);
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.True(send.IsFocused);
        Enter(window);

        await UiTestHost.WaitForAsync(() => runspace.PendingHostPrompt is null && !runspace.IsBusy && !card.IsVisible && command.IsFocused);
        Assert.Contains(runspace.ConsoleEntries, entry => entry.Text == "default name matches:True|length:13|backup supplied:False");
        Assert.DoesNotContain(SamplePassword, runspace.ConsoleTranscript, StringComparison.Ordinal);
        Assert.DoesNotContain("Private.User@lab.invalid", runspace.ConsoleTranscript, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('z', 13), runspace.ConsoleTranscript, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task SwitchingRunspacesDiscardsCredentialDraftButKeepsSingleFieldPromptPending()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var runspace = vm.SelectedRunspace!;
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var peer = vm.SelectedRunspace!;
        vm.SelectedRunspace = runspace;
        var (card, command, send) = Controls(window);
        Assert.True(command.Focus());
        runspace.CommandText = PromptScript("Add-PromptField 'Account' 'Service account' ([pscredential])", """
            Write-Host "single:$($answer.Account.UserName)|length:$($answer.Account.Password.Length)"
            $answer.Account.Password.Dispose()
            """);
        Enter(window);
        var pending = await WaitForPromptAsync(shell, card);
        Assert.Equal(HostPromptFieldKind.Credential, Assert.Single(pending.Fields).Kind);
        var (userName, password) = CredentialFields(card, 0, Label);
        Assert.True(userName.IsFocused);
        window.KeyTextInput("Draft.User");
        Assert.Equal("Draft.User", userName.Text);
        Enter(window);
        Assert.True(password.IsFocused);
        window.KeyTextInput(SamplePassword);
        Assert.Equal(SamplePassword.Length, password.Text?.Length);

        vm.SelectedRunspace = peer;
        await UiTestHost.WaitForAsync(() => !card.IsVisible && command.IsFocused);
        Assert.Same(pending, runspace.PendingHostPrompt);
        AssertCredentialEmpty(userName, password);
        peer.CommandText = "Write-Host 'peer remains responsive'";
        Enter(window);
        await UiTestHost.WaitForAsync(() => !peer.IsBusy && peer.ConsoleEntries.Any(entry => entry.Text == "peer remains responsive"));

        vm.SelectedRunspace = runspace;
        await UiTestHost.WaitForAsync(() => card.IsVisible);
        Assert.Same(pending, runspace.PendingHostPrompt);
        (userName, password) = CredentialFields(card, 0, Label);
        AssertCredentialEmpty(userName, password);
        Assert.True(userName.Focus());
        window.KeyTextInput("Fresh.User");
        Enter(window);
        Assert.True(password.IsFocused);
        Enter(window);
        Assert.True(send.IsFocused);
        Assert.Same(pending, runspace.PendingHostPrompt);
        Enter(window);

        await UiTestHost.WaitForAsync(() => runspace.PendingHostPrompt is null && !runspace.IsBusy && !card.IsVisible && command.IsFocused);
        AssertCredentialEmpty(userName, password);
        Assert.Contains(runspace.ConsoleEntries, entry => entry.Text == "single:Fresh.User|length:0");
        Assert.DoesNotContain(SamplePassword, runspace.ConsoleTranscript, StringComparison.Ordinal);
        Assert.DoesNotContain(SamplePassword, peer.ConsoleTranscript, StringComparison.Ordinal);
    }

    private static async Task AssertPasswordProtectedAsync(Window window, HostPromptCard card, TextBox password)
    {
        Assert.Equal(SamplePassword.Length, password.Text?.Length);
        Assert.NotEqual(default, password.PasswordChar);
        Assert.False(password.RevealPassword);
        Assert.False(password.IsUndoEnabled);
        Assert.False(password.CanUndo);
        AssertCardTextExcludes(card, SamplePassword);

        password.SelectAll();
        Assert.False(password.CanCopy);
        Assert.False(password.CanCut);
        var clipboard = window.Clipboard!;
        const string sentinel = "clipboard unchanged";
        await clipboard.SetTextAsync(sentinel);
        var gesture = Assert.Single(window.GetPlatformSettings()!.HotkeyConfiguration.Copy, item => item.Key == Key.C);
        var modifier = gesture.KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
        Press(window, Key.C, PhysicalKey.C, modifier);
        Assert.Equal(sentinel, await clipboard.TryGetTextAsync());
        Press(window, Key.X, PhysicalKey.X, modifier);
        Assert.Equal(sentinel, await clipboard.TryGetTextAsync());
        Assert.Equal(SamplePassword.Length, password.Text?.Length);
        Press(window, Key.Z, PhysicalKey.Z, modifier);
        Assert.Equal(SamplePassword.Length, password.Text?.Length);
    }

    private static void AssertCardTextExcludes(HostPromptCard card, string secret)
    {
        foreach (var control in card.GetVisualDescendants().OfType<Control>())
        {
            Assert.DoesNotContain(secret, AutomationProperties.GetName(control) ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain(secret, AutomationProperties.GetHelpText(control) ?? "", StringComparison.Ordinal);
            var tip = ToolTip.GetTip(control);
            Assert.DoesNotContain(secret, tip is TextBlock label ? label.Text ?? "" : tip?.ToString() ?? "", StringComparison.Ordinal);
            if (control is TextBlock text)
            {
                Assert.DoesNotContain(secret, text.Text ?? "", StringComparison.Ordinal);
            }
        }
    }

    private static void AssertCredentialEmpty(TextBox userName, TextBox password)
    {
        Assert.True(string.IsNullOrEmpty(userName.Text));
        Assert.True(string.IsNullOrEmpty(password.Text));
    }

    private static string PromptScript(string fields, string continuation) => $$"""
        $fields = [System.Collections.ObjectModel.Collection[System.Management.Automation.Host.FieldDescription]]::new()
        function Add-PromptField([string]$name, [string]$label, [type]$type) {
          $field = [System.Management.Automation.Host.FieldDescription]::new($name)
          $field.Label = $label
          $field.SetParameterType($type)
          $field.IsMandatory = $true
          $fields.Add($field)
        }
        {{fields}}
        $answer = $Host.UI.Prompt('Structured input', 'Complete the form', $fields)
        {{continuation}}
        """;

    private static async Task<HostPromptRequest> WaitForPromptAsync(UiShellHandle shell, HostPromptCard card)
    {
        var runspace = shell.ViewModel.SelectedRunspace!;
        await UiTestHost.WaitForAsync(() => runspace.PendingHostPrompt is not null && card.IsVisible && card.IsKeyboardFocusWithin);
        var prompt = Assert.IsType<HostPromptRequest>(runspace.PendingHostPrompt);
        Assert.Equal(HostPromptKind.Structured, prompt.Kind);
        return prompt;
    }

    private static (HostPromptCard Card, TextBox Command, Button Send) Controls(Window window)
    {
        var card = UiTestHost.FindRequiredDescendant<HostPromptCard>(window, "RunspaceHostPrompt");
        return (card, UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox"),
            Assert.IsType<Button>(card.FindControl<Button>("HostPromptSend")));
    }

    private static (TextBox UserName, TextBox Password) CredentialFields(HostPromptCard card, int suffix, string label) =>
        (Field<TextBox>(card, $"HostPromptFieldUserName{suffix}", $"{label} user name"),
            Field<TextBox>(card, $"HostPromptFieldPassword{suffix}", $"{label} password"));

    private static T Field<T>(HostPromptCard card, string id, string label) where T : Control
    {
        var control = UiTestHost.FindRequiredDescendant<T>(card, id);
        Assert.Equal(id, AutomationProperties.GetAutomationId(control));
        Assert.Equal(label, AutomationProperties.GetName(control));
        Assert.True(control.IsEffectivelyVisible);
        return control;
    }

    private static Rect BoundsInWindow(Control control, Window window) =>
        new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);

    private static void Enter(Window window) => Press(window, Key.Enter, PhysicalKey.Enter);

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
