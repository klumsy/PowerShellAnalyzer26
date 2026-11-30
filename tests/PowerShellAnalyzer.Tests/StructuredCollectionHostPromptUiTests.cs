using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class StructuredCollectionHostPromptUiTests
{
    private const string DraftSecret = "headless-collection-draft-only";
    private const string DefaultSecret = "headless-collection-default-only";

    [AvaloniaFact]
    public async Task HitTestedRowEditsPreserveOrderAndDistinguishBlankFromEmptyInAMixedPrompt()
    {
        const string literal = "  $([string]123), east  ";
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 700;
        window.Height = 650;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var (card, command, send, cancel) = Controls(window);
        await UiTestHost.WaitForAsync(() => window.ClientSize == new Size(700, 650));

        Assert.True(command.Focus());
        runspace.CommandText = PromptScript("""
            Add-PromptField 'Labels' 'Report labels' ([string[]])
            Add-PromptField 'Retries' 'Retry count' ([int])
            Add-PromptField 'Blank' 'One blank value' ([object[]])
            Add-PromptField 'Empty' 'No values' ([string[]])
            """, """
            Write-Host "labels:$($answer.Labels.GetType().Name):$($answer.Labels.Length):<$($answer.Labels[0])>|<$($answer.Labels[1])>"
            Write-Host "retries:$($answer.Retries.GetType().Name):$($answer.Retries)"
            Write-Host "blank:$($answer.Blank.GetType().Name):$($answer.Blank.Length):$($answer.Blank[0].GetType().Name):$($answer.Blank[0].Length)"
            Write-Host "empty:$($answer.Empty.GetType().Name):$($answer.Empty.Length)"
            """);
        Enter(window);
        var pending = await WaitForPromptAsync(shell, card);
        Assert.Equal(new[] { true, false, true, true }, pending.Fields.Select(field => field.IsCollection));

        var firstAdd = AddButton(card, 0);
        var scroll = Assert.IsType<ScrollViewer>(firstAdd.FindAncestorOfType<ScrollViewer>());
        var viewport = Assert.IsType<ScrollContentPresenter>(firstAdd.FindAncestorOfType<ScrollContentPresenter>());
        var emptyAdd = AddButton(card, 3);
        await UiTestHost.WaitForAsync(() => Hits(window, firstAdd) && scroll.Viewport.Height > 0);
        AssertActionsOutsideViewport(window, viewport, command, send, cancel);

        Assert.True(firstAdd.IsFocused);
        Enter(window);
        var first = Item(card, 0, 0);
        Assert.True(first.IsFocused);
        await TypeAsync(window, first, literal);
        Enter(window);
        Assert.True(firstAdd.IsFocused);
        Enter(window);
        await TypeAsync(window, Item(card, 0, 1), "remove me");
        await ClickAsync(window, firstAdd);
        var last = Item(card, 0, 2);
        await TypeAsync(window, last, "last, item");
        scroll.ScrollToHome();
        await UiTestHost.WaitForAsync(() => scroll.Offset.Y == 0 && scroll.Extent.Height > scroll.Viewport.Height);
        Assert.False(Hits(window, emptyAdd));
        await ClickAsync(window, RemoveButton(card, 0, 1));
        Assert.Equal(new[] { literal, "last, item" }, Items(card, 0).Select(item => item.Text));
        Assert.Same(last, Item(card, 0, 2));
        Assert.Equal("Report labels item 2", AutomationProperties.GetName(last));
        Assert.Same(pending, runspace.PendingHostPrompt);

        Assert.True(last.IsFocused);
        Enter(window);
        Assert.True(firstAdd.IsFocused);
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.True(ControlById<TextBox>(card, "HostPromptFieldInput1").IsFocused);
        window.KeyTextInput("17");
        await ClickAsync(window, AddButton(card, 2));
        Assert.True(string.IsNullOrEmpty(Assert.Single(Items(card, 2)).Text));
        Assert.Empty(Items(card, 3));
        Assert.True(scroll.Offset.Y > 0);
        AssertActionsOutsideViewport(window, viewport, command, send, cancel);
        await ClickAsync(window, send);

        await UiTestHost.WaitForAsync(() => !card.IsVisible && !runspace.IsBusy && command.IsFocused);
        Assert.Null(runspace.PendingHostPrompt);
        Assert.Contains(runspace.ConsoleEntries, entry => entry.Text == $"labels:String[]:2:<{literal}>|<last, item>");
        Assert.Contains(runspace.ConsoleEntries, entry => entry.Text == "retries:Int32:17");
        Assert.Contains(runspace.ConsoleEntries, entry => entry.Text == "blank:Object[]:1:String:0");
        Assert.Contains(runspace.ConsoleEntries, entry => entry.Text == "empty:String[]:0");
    }

    [AvaloniaFact]
    public async Task SecureCollectionDraftIsClipboardProtectedAndClearedWhenUsingAnUnexposedDefault()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var (card, command, send, _) = Controls(window);
        Assert.True(command.Focus());
        runspace.CommandText = PromptScript("""
            Add-PromptField 'Tokens' 'Default tokens' ([System.Security.SecureString[]])
            $defaultPassword = ConvertTo-SecureString ('headless-' + 'collection-default-only') -AsPlainText -Force
            $fields[0].DefaultValue = [psobject]::AsPSObject([System.Security.SecureString[]] @($defaultPassword))
            Add-PromptField 'Notes' 'Optional notes' ([string[]])
            $fields[1].IsMandatory = $false
            """, """
            $defaultPassword.Dispose()
            Write-Host "default:$($answer.Tokens.GetType().Name):$($answer.Tokens.Length):$($answer.Tokens[0].Length)|notes supplied:$($answer.ContainsKey('Notes'))"
            $answer.Tokens[0].Dispose()
            """);
        Enter(window);
        var pending = await WaitForPromptAsync(shell, card);
        Assert.True(pending.Fields[0].HasDefault);
        Assert.False(pending.Fields[1].IsRequired);
        var tokenMode = ControlById<ComboBox>(card, "HostPromptFieldChoice0");
        var noteMode = ControlById<ComboBox>(card, "HostPromptFieldChoice1");
        var tokenAdd = AddButton(card, 0);
        Assert.True(tokenMode.IsFocused);
        Assert.Equal("Enter value", tokenMode.SelectedItem);
        Assert.Empty(Items(card, 0));
        AssertNoProjectedSecret(card, DefaultSecret);

        await ClickAsync(window, tokenAdd);
        var draft = Item(card, 0, 0);
        await TypeAsync(window, draft, DraftSecret);
        await AssertClipboardProtectedAsync(window, draft);
        AssertNoProjectedSecret(card, DraftSecret);

        Assert.True(tokenMode.Focus());
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal("Use default", tokenMode.SelectedItem);
        Assert.False(tokenAdd.IsEffectivelyVisible);
        Assert.True(string.IsNullOrEmpty(draft.Text));
        Assert.Same(pending, runspace.PendingHostPrompt);
        AssertNoProjectedSecret(card, DefaultSecret);

        Press(window, Key.Up, PhysicalKey.ArrowUp);
        Assert.Equal("Enter value", tokenMode.SelectedItem);
        Assert.True(tokenAdd.IsEffectivelyVisible);
        Assert.Empty(Items(card, 0));
        Press(window, Key.Down, PhysicalKey.ArrowDown);

        await ClickAsync(window, AddButton(card, 1));
        await TypeAsync(window, Item(card, 1, 0), "this must not be submitted");
        Assert.True(noteMode.Focus());
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal("Omit", noteMode.SelectedItem);
        Assert.False(AddButton(card, 1).IsEffectivelyVisible);
        await ClickAsync(window, send);

        await UiTestHost.WaitForAsync(() => !card.IsVisible && !runspace.IsBusy && command.IsFocused);
        Assert.Null(runspace.PendingHostPrompt);
        Assert.Contains(runspace.ConsoleEntries, entry =>
            entry.Text == $"default:SecureString[]:1:{DefaultSecret.Length}|notes supplied:False");
        Assert.DoesNotContain(DraftSecret, runspace.ConsoleTranscript, StringComparison.Ordinal);
        Assert.DoesNotContain(DefaultSecret, runspace.ConsoleTranscript, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task ReturningToTheWaitingRunspaceReopensTheSameRequestWithoutItsSecureRows()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var runspace = vm.SelectedRunspace!;
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var peer = vm.SelectedRunspace!;
        vm.SelectedRunspace = runspace;
        var (card, command, send, _) = Controls(window);

        Assert.True(command.Focus());
        runspace.CommandText = PromptScript("""
            Add-PromptField 'Tokens' 'Tokens' ([System.Security.SecureString[]])
            """, """
            Write-Host "fresh:$($answer.Tokens.Length):$($answer.Tokens[0].Length)"
            $answer.Tokens[0].Dispose()
            """);
        Enter(window);
        var pending = await WaitForPromptAsync(shell, card);
        await ClickAsync(window, AddButton(card, 0));
        var oldItem = Item(card, 0, 0);
        await TypeAsync(window, oldItem, DraftSecret);

        vm.SelectedRunspace = peer;
        await UiTestHost.WaitForAsync(() => !card.IsVisible && command.IsFocused);
        Assert.Same(pending, runspace.PendingHostPrompt);
        Assert.Null(peer.PendingHostPrompt);
        Assert.True(string.IsNullOrEmpty(oldItem.Text));
        peer.CommandText = "Write-Host 'peer remains responsive'";
        Enter(window);
        await UiTestHost.WaitForAsync(() => !peer.IsBusy &&
            peer.ConsoleEntries.Any(entry => entry.Text == "peer remains responsive"));

        vm.SelectedRunspace = runspace;
        await UiTestHost.WaitForAsync(() => card.IsVisible);
        Assert.Same(pending, runspace.PendingHostPrompt);
        Assert.Empty(Items(card, 0));
        await ClickAsync(window, AddButton(card, 0));
        var fresh = Item(card, 0, 0);
        Assert.NotSame(oldItem, fresh);
        Assert.True(string.IsNullOrEmpty(fresh.Text));
        await TypeAsync(window, fresh, "new");
        await ClickAsync(window, send);

        await UiTestHost.WaitForAsync(() => !card.IsVisible && !runspace.IsBusy && command.IsFocused);
        Assert.Null(runspace.PendingHostPrompt);
        Assert.True(string.IsNullOrEmpty(fresh.Text));
        Assert.Contains(runspace.ConsoleEntries, entry => entry.Text == "fresh:1:3");
        Assert.DoesNotContain(DraftSecret, runspace.ConsoleTranscript, StringComparison.Ordinal);
        Assert.DoesNotContain(DraftSecret, peer.ConsoleTranscript, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task OwnedDebuggerSubmitsBooleanItemsOnlyAfterEachChoiceIsExplicit()
    {
        using var script = new ScriptFile(PromptScript("""
            Add-PromptField 'Flags' 'Flags' ([bool[]])
            """, """
            Write-Host "private:$($answer.Flags.GetType().Name):$($answer.Flags.Length):$($answer.Flags[0])|$($answer.Flags[1])"
            """));
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await shell.ViewModel.OpenDocumentFromPathAsync(script.Path, TestContext.Current.CancellationToken);
        shell.Window.FindControl<MenuItem>("StartOwnedScriptDebuggerMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var window = Assert.Single(shell.Window.OwnedWindows.OfType<OwnedScriptDebuggerWindow>());
        var debugger = Assert.IsType<OwnedScriptDebuggerViewModel>(window.DataContext);
        window.Width = 700;
        window.Height = window.MinHeight;
        debugger.CopyWorkspaceBreakpoints = false;
        await ClickAsync(window, window.FindControl<Button>("OwnedDebugLaunch")!);
        await UiTestHost.WaitForAsync(() => debugger.StopId is not null && debugger.CanResume);
        await ClickAsync(window, window.FindControl<Button>("OwnedDebugContinue")!);

        var card = window.FindControl<HostPromptCard>("OwnedDebugHostPrompt")!;
        await UiTestHost.WaitForAsync(() => debugger.PendingHostPrompt is not null && card.IsKeyboardFocusWithin);
        var pending = Assert.IsType<HostPromptRequest>(debugger.PendingHostPrompt);
        var field = Assert.Single(pending.Fields);
        Assert.Equal(HostPromptFieldKind.Boolean, field.Kind);
        Assert.True(field.IsCollection);
        var (workbenchCard, _, _, _) = Controls(shell.Window);
        Assert.False(workbenchCard.IsEffectivelyVisible);
        Assert.All(shell.ViewModel.Runspaces, runspace => Assert.Null(runspace.PendingHostPrompt));

        var send = card.FindControl<Button>("HostPromptSend")!;
        var add = AddButton(card, 0);
        Assert.True(add.IsFocused);
        Enter(window);
        var first = ControlById<ComboBox>(card, "HostPromptFieldItemChoice0_0");
        Assert.True(first.IsFocused);
        Assert.Equal(-1, first.SelectedIndex);
        Assert.False(send.IsEnabled);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal("False", first.SelectedItem);
        Assert.True(send.IsEnabled);

        await ClickAsync(window, add);
        var second = ControlById<ComboBox>(card, "HostPromptFieldItemChoice0_1");
        Assert.True(second.IsFocused);
        Assert.Equal(-1, second.SelectedIndex);
        Assert.False(send.IsEnabled);
        Assert.Same(pending, debugger.PendingHostPrompt);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal("True", second.SelectedItem);
        Assert.True(send.IsEnabled);
        await ClickAsync(window, send);

        await UiTestHost.WaitForAsync(() => debugger.PendingHostPrompt is null && !card.IsEffectivelyVisible &&
            debugger.Output.Contains("private:Boolean[]:2:False|True", StringComparison.Ordinal));
        Assert.False(workbenchCard.IsEffectivelyVisible);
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

    private static (HostPromptCard Card, TextBox Command, Button Send, Button Cancel) Controls(Window window)
    {
        var card = UiTestHost.FindRequiredDescendant<HostPromptCard>(window, "RunspaceHostPrompt");
        return (card, UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox"),
            card.FindControl<Button>("HostPromptSend")!, card.FindControl<Button>("HostPromptStop")!);
    }

    private static Button AddButton(HostPromptCard card, int field) =>
        ControlById<Button>(card, $"HostPromptFieldAdd{field}");

    private static Button RemoveButton(HostPromptCard card, int field, int item) =>
        ControlById<Button>(card, $"HostPromptFieldItemRemove{field}_{item}");

    private static TextBox Item(HostPromptCard card, int field, int item) =>
        ControlById<TextBox>(card, $"{ItemPrefix(field)}{item}");

    private static TextBox[] Items(HostPromptCard card, int field) => card.GetVisualDescendants().OfType<TextBox>()
        .Where(input => input.IsEffectivelyVisible &&
            AutomationProperties.GetAutomationId(input)?.StartsWith(ItemPrefix(field), StringComparison.Ordinal) == true)
        .ToArray();

    private static string ItemPrefix(int field) => $"HostPromptFieldItemInput{field}_";

    private static T ControlById<T>(HostPromptCard card, string id) where T : Control
    {
        var controls = card.GetVisualDescendants().OfType<T>().ToArray();
        var matches = controls.Where(control => AutomationProperties.GetAutomationId(control) == id).ToArray();
        Assert.True(matches.Length == 1, $"Expected one {typeof(T).Name} with automation ID '{id}', found {matches.Length}. " +
            $"Rendered IDs: {string.Join(", ", controls.Select(control => AutomationProperties.GetAutomationId(control) ?? control.Name ?? "<unnamed>"))}");
        return matches[0];
    }

    private static async Task TypeAsync(Window window, TextBox input, string text)
    {
        await ClickAsync(window, input);
        Assert.True(input.IsFocused);
        window.KeyTextInput(text);
        Assert.Equal(text.Length, input.Text?.Length);
    }

    private static async Task AssertClipboardProtectedAsync(Window window, TextBox input)
    {
        Assert.NotEqual(default, input.PasswordChar);
        Assert.False(input.RevealPassword);
        Assert.False(input.IsUndoEnabled);
        Assert.False(input.CanUndo);
        input.SelectAll();
        Assert.False(input.CanCopy);
        Assert.False(input.CanCut);
        var clipboard = window.Clipboard!;
        const string sentinel = "clipboard unchanged";
        await clipboard.SetTextAsync(sentinel);
        var copy = Assert.Single(window.GetPlatformSettings()!.HotkeyConfiguration.Copy, gesture => gesture.Key == Key.C);
        var modifier = copy.KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
        Press(window, Key.C, PhysicalKey.C, modifier);
        Assert.Equal(sentinel, await clipboard.TryGetTextAsync());
        Press(window, Key.X, PhysicalKey.X, modifier);
        Assert.Equal(sentinel, await clipboard.TryGetTextAsync());
        Press(window, Key.Z, PhysicalKey.Z, modifier);
        Assert.Equal(DraftSecret.Length, input.Text?.Length);
    }

    private static void AssertNoProjectedSecret(HostPromptCard card, string secret)
    {
        foreach (var control in card.GetVisualDescendants().OfType<Control>())
        {
            Assert.DoesNotContain(secret, AutomationProperties.GetName(control) ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain(secret, AutomationProperties.GetHelpText(control) ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain(secret, (control as TextBlock)?.Text ?? "", StringComparison.Ordinal);
            var tip = ToolTip.GetTip(control);
            Assert.DoesNotContain(secret, tip is TextBlock label ? label.Text ?? "" : tip?.ToString() ?? "", StringComparison.Ordinal);
            if (control is TextBox input && input.PasswordChar == default)
            {
                Assert.DoesNotContain(secret, input.Text ?? "", StringComparison.Ordinal);
            }
        }
    }

    private static void AssertActionsOutsideViewport(Window window, ScrollContentPresenter viewport, params Control[] actions)
    {
        var fieldArea = BoundsInWindow(viewport, window);
        var client = new Rect(window.ClientSize);
        foreach (var action in actions)
        {
            var bounds = BoundsInWindow(action, window);
            Assert.True(bounds.Width > 0 && bounds.Height > 0 && client.Contains(bounds), $"{action.Name}: {bounds}");
            Assert.False(bounds.Intersects(fieldArea), $"{action.Name} overlaps the collection field viewport.");
        }
    }

    private static Rect BoundsInWindow(Control control, Window window) =>
        new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);

    private static bool Hits(Window window, Control control) =>
        control.IsEffectivelyVisible && control.Bounds.Width > 0 && control.Bounds.Height > 0 &&
        window.InputHitTest(BoundsInWindow(control, window).Center) is Visual hit &&
        hit.GetSelfAndVisualAncestors().Contains(control);

    private static async Task ClickAsync(Window window, Control control)
    {
        await UiTestHost.WaitForAsync(() => control.Bounds.Width > 0 && control.Bounds.Height > 0);
        if (!Hits(window, control))
        {
            control.BringIntoView();
        }
        await UiTestHost.WaitForAsync(() => Hits(window, control));
        Assert.True(control.IsEffectivelyEnabled);
        var point = BoundsInWindow(control, window).Center;
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private static void Enter(Window window) => Press(window, Key.Enter, PhysicalKey.Enter);

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }

    private sealed class ScriptFile : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-collection-prompt-");
        public string Path { get; }

        public ScriptFile(string source)
        {
            Path = System.IO.Path.Combine(_directory.FullName, "Owned.ps1");
            File.WriteAllText(Path, source);
        }

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
