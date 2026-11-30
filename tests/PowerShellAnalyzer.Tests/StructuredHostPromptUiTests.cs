using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class StructuredHostPromptUiTests
{
    private const string SampleSecret = "headless-structured-synthetic-only";
    private const string MixedFields = """
        Add-PromptField 'Report' 'Report title' ([string])
        Add-PromptField 'Retries' 'Retry count' ([int])
        Add-PromptField 'Token' 'Synthetic token' ([System.Security.SecureString])
        Add-PromptField 'Publish' 'Publish report' ([bool])
        """;

    [AvaloniaFact]
    public async Task KeyboardSubmitsTypedFieldsOnlyAfterAnExplicitBooleanChoice()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 700;
        window.Height = 650;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var (card, command, send, _) = Controls(window);
        await UiTestHost.WaitForAsync(() => window.ClientSize == new Size(700, 650));

        Assert.True(command.Focus());
        runspace.CommandText = PromptScript(MixedFields, """
            Write-Host "submitted:$($answer.Report)|$($answer.Retries.GetType().Name):$($answer.Retries)|$($answer.Publish.GetType().Name):$($answer.Publish)|length:$($answer.Token.Length)"
            """);
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await WaitForPromptAsync(shell, card);
        var title = Field<TextBox>(card, "Report title");
        var count = Field<TextBox>(card, "Retry count");
        var token = Field<TextBox>(card, "Synthetic token");
        var publish = Field<ComboBox>(card, "Publish report");
        var pending = runspace.PendingHostPrompt;
        var caption = Assert.Single(card.GetVisualDescendants().OfType<TextBlock>(),
            label => label.Text == "Report title *");
        await UiTestHost.WaitForAsync(() => title.Bounds.Width > 0 && caption.Bounds.Width > 0);
        var labelBounds = BoundsInWindow(caption, window);
        var inputBounds = BoundsInWindow(title, window);
        Assert.True(labelBounds.Right <= inputBounds.Left && labelBounds.Top < inputBounds.Bottom &&
            labelBounds.Bottom > inputBounds.Top);

        Assert.True(title.IsFocused);
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.True(title.IsFocused);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyTextInput("Night shift");
        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.True(count.IsFocused);
        Assert.Same(pending, runspace.PendingHostPrompt);
        window.KeyTextInput("2147483648");
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.True(token.IsFocused);
        Assert.NotEqual(default, token.PasswordChar);
        Assert.False(token.IsUndoEnabled);
        window.KeyTextInput(SampleSecret);
        Assert.Equal(SampleSecret.Length, token.Text?.Length ?? -1);
        token.SelectAll();
        Assert.False(token.CanCopy);
        Assert.False(token.CanCut);
        Assert.False(token.RevealPassword);
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.True(publish.IsFocused);
        Assert.Equal(-1, publish.SelectedIndex);
        Assert.False(send.IsEnabled);

        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.Same(pending, runspace.PendingHostPrompt);
        Assert.Equal(-1, publish.SelectedIndex);
        Assert.True(runspace.IsBusy);
        if (publish.IsDropDownOpen)
        {
            Press(window, Key.Escape, PhysicalKey.Escape);
        }

        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal("False", publish.SelectedItem);
        Assert.True(send.IsEnabled);
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.True(send.IsFocused);
        Press(window, Key.Enter, PhysicalKey.Enter);
        var error = Assert.Single(card.GetVisualDescendants().OfType<TextBlock>(),
            label => label.Name == "HostPromptFieldError1");
        Assert.Same(pending, runspace.PendingHostPrompt);
        Assert.True(error.IsEffectivelyVisible);
        Assert.Contains("2147483647", error.Text);
        Assert.True(count.IsFocused);
        Assert.Equal(SampleSecret.Length, token.Text?.Length ?? -1);

        count.SelectAll();
        window.KeyTextInput("-17");
        Assert.False(error.IsEffectivelyVisible);
        Press(window, Key.Tab, PhysicalKey.Tab);
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal("False", publish.SelectedItem);
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.True(send.IsFocused);
        Press(window, Key.Enter, PhysicalKey.Enter);

        await UiTestHost.WaitForAsync(() => !card.IsVisible && !runspace.IsBusy && command.IsFocused);
        Assert.Null(runspace.PendingHostPrompt);
        Assert.Contains(runspace.ConsoleEntries,
            entry => entry.Text == $"submitted:Night shift|Int32:-17|Boolean:False|length:{SampleSecret.Length}");
        Assert.True(string.IsNullOrEmpty(token.Text));
        Assert.DoesNotContain(SampleSecret, runspace.ConsoleTranscript, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task KeyboardCanUseAnUnexposedSecureDefaultAndOmitAnOptionalField()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var (card, command, send, _) = Controls(window);

        Assert.True(command.Focus());
        runspace.CommandText = PromptScript("""
            Add-PromptField 'Token' 'Default token' ([System.Security.SecureString])
            $fields[0].DefaultValue = [psobject] (ConvertTo-SecureString ('z' * 13) -AsPlainText -Force)
            Add-PromptField 'Note' 'Optional note' ([string])
            $fields[1].IsMandatory = $false
            """, """
            Write-Host "default length:$($answer.Token.Length)|note supplied:$($answer.ContainsKey('Note'))"
            """);
        Press(window, Key.Enter, PhysicalKey.Enter);
        await WaitForPromptAsync(shell, card);
        var token = Field<TextBox>(card, "Default token");
        var tokenMode = Field<ComboBox>(card, "Default token response mode");
        var note = Field<TextBox>(card, "Optional note");
        var noteMode = Field<ComboBox>(card, "Optional note response mode");

        Assert.True(tokenMode.IsFocused);
        Assert.True(string.IsNullOrEmpty(token.Text));
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.True(token.IsFocused);
        window.KeyTextInput(SampleSecret);
        Assert.Equal(SampleSecret.Length, token.Text?.Length ?? -1);
        Press(window, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.True(tokenMode.IsFocused);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal("Use default", tokenMode.SelectedItem);
        Assert.False(token.IsEffectivelyVisible);
        Assert.True(string.IsNullOrEmpty(token.Text));

        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.True(noteMode.IsFocused);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal("Omit", noteMode.SelectedItem);
        Assert.False(note.IsEffectivelyVisible);
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.True(send.IsFocused);
        Press(window, Key.Enter, PhysicalKey.Enter);

        await UiTestHost.WaitForAsync(() => !card.IsVisible && !runspace.IsBusy && command.IsFocused);
        Assert.Contains(runspace.ConsoleEntries, entry => entry.Text == "default length:13|note supplied:False");
        Assert.DoesNotContain(SampleSecret, runspace.ConsoleTranscript, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task LongPromptClipsAndScrollsItsFieldsWithoutHidingTheReplOrActions()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 700;
        window.Height = 650;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var (card, command, send, cancel) = Controls(window);
        var results = UiTestHost.FindRequiredDescendant<TabControl>(window, "ResultTabControl");
        await UiTestHost.WaitForAsync(() => window.ClientSize == new Size(700, 650) && results.Bounds.Height > 0);
        var initialResultsHeight = results.Bounds.Height;

        Assert.True(command.Focus());
        runspace.CommandText = PromptScript("""
            1..12 | ForEach-Object { Add-PromptField "Field$_" "Input $_" ([string]) }
            """, "Write-Host 'must not continue'");
        Press(window, Key.Enter, PhysicalKey.Enter);
        await WaitForPromptAsync(shell, card);
        var first = Field<TextBox>(card, "Input 1");
        var last = Field<TextBox>(card, "Input 12");
        var scroll = Assert.IsType<ScrollViewer>(first.FindAncestorOfType<ScrollViewer>());
        var presenter = Assert.IsType<ScrollContentPresenter>(first.FindAncestorOfType<ScrollContentPresenter>());
        Assert.Same(scroll, last.FindAncestorOfType<ScrollViewer>());
        await UiTestHost.WaitForAsync(() => scroll.Viewport.Height > 0 && scroll.Extent.Height > scroll.Viewport.Height);

        var client = new Rect(window.ClientSize);
        var viewport = BoundsInWindow(presenter, window);
        Assert.True(viewport.Contains(BoundsInWindow(first, window).Center));
        Assert.True(BoundsInWindow(last, window).Top >= viewport.Bottom);
        Assert.True(results.Bounds.Height > 0);
        Assert.True(BoundsInWindow(results, window).Bottom <= BoundsInWindow(card, window).Top + 1);
        foreach (var control in new Control[] { command, send, cancel })
        {
            var bounds = BoundsInWindow(control, window);
            Assert.True(bounds.Width > 0 && bounds.Height > 0 && client.Contains(bounds), $"{control.Name}: {bounds}");
            Assert.False(viewport.Intersects(bounds), $"{control.Name} overlaps the field viewport.");
        }
        var clipped = card.GetVisualDescendants().OfType<TextBox>()
            .Where(box => box.IsEffectivelyVisible && ReferenceEquals(box.FindAncestorOfType<ScrollViewer>(), scroll))
            .FirstOrDefault(box =>
            {
                var center = BoundsInWindow(box, window).Center;
                return center.Y > viewport.Bottom && client.Contains(center);
            });
        Assert.NotNull(clipped);
        Assert.False(Hits(window, clipped));

        window.MouseMove(viewport.Center);
        window.MouseWheel(viewport.Center, new Vector(0, -30));
        await UiTestHost.WaitForAsync(() => scroll.Offset.Y > 0 && viewport.Contains(BoundsInWindow(last, window).Center));
        Assert.True(Hits(window, last));
        Click(window, last);
        Assert.True(last.IsFocused);
        window.KeyTextInput("Reached by scrolling");
        Assert.Equal("Reached by scrolling", last.Text);

        Assert.True(Hits(window, cancel));
        Click(window, cancel);
        await UiTestHost.WaitForAsync(() => !card.IsVisible && !runspace.IsBusy && command.IsFocused &&
            Math.Abs(results.Bounds.Height - initialResultsHeight) < 1);
        Assert.DoesNotContain(runspace.ConsoleEntries, entry => entry.Text == "must not continue");
    }

    [AvaloniaFact]
    public async Task SwitchingRunspacesDiscardsDraftsAndCancelRestoresCommandFocus()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var runspace = vm.SelectedRunspace!;
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var peer = vm.SelectedRunspace!;
        vm.SelectedRunspace = runspace;
        var (card, command, _, cancel) = Controls(window);

        Assert.True(command.Focus());
        runspace.CommandText = PromptScript(MixedFields, "Write-Host 'must not continue'");
        Press(window, Key.Enter, PhysicalKey.Enter);
        await WaitForPromptAsync(shell, card);
        var pending = runspace.PendingHostPrompt;
        var (title, token, publish) = TypeDraft();
        runspace.CommandText = "# preserve the next command";

        vm.SelectedRunspace = peer;
        await UiTestHost.WaitForAsync(() => !card.IsVisible && command.IsFocused);
        Assert.Same(pending, runspace.PendingHostPrompt);
        Assert.True(string.IsNullOrEmpty(title.Text));
        Assert.True(string.IsNullOrEmpty(token.Text));
        Assert.Equal(-1, publish.SelectedIndex);
        peer.CommandText = "Write-Host 'peer remains responsive'";
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !peer.IsBusy &&
            peer.ConsoleEntries.Any(entry => entry.Text == "peer remains responsive"));

        vm.SelectedRunspace = runspace;
        await UiTestHost.WaitForAsync(() => card.IsVisible && Hits(window, cancel));
        Assert.Same(pending, runspace.PendingHostPrompt);
        Assert.True(string.IsNullOrEmpty(Field<TextBox>(card, "Report title").Text));
        Assert.True(string.IsNullOrEmpty(Field<TextBox>(card, "Synthetic token").Text));
        Assert.Equal(-1, Field<ComboBox>(card, "Publish report").SelectedIndex);
        (title, token, publish) = TypeDraft();

        Click(window, cancel);
        await UiTestHost.WaitForAsync(() => !card.IsVisible && !runspace.IsBusy && command.IsFocused);
        Assert.Null(runspace.PendingHostPrompt);
        Assert.Equal("Execution stopped.", runspace.StatusText);
        Assert.Equal("# preserve the next command", command.Text);
        Assert.True(string.IsNullOrEmpty(title.Text));
        Assert.True(string.IsNullOrEmpty(token.Text));
        Assert.Equal(-1, publish.SelectedIndex);
        Assert.DoesNotContain(runspace.ConsoleEntries, entry => entry.Text == "must not continue");
        Assert.DoesNotContain(SampleSecret, runspace.ConsoleTranscript, StringComparison.Ordinal);

        (TextBox Title, TextBox Token, ComboBox Publish) TypeDraft()
        {
            var title = Field<TextBox>(card, "Report title");
            var token = Field<TextBox>(card, "Synthetic token");
            var publish = Field<ComboBox>(card, "Publish report");
            Assert.True(title.Focus());
            window.KeyTextInput("Unsent title");
            Assert.Equal("Unsent title", title.Text);
            Assert.True(token.Focus());
            window.KeyTextInput(SampleSecret);
            Assert.Equal(SampleSecret.Length, token.Text?.Length ?? -1);
            Assert.True(publish.Focus());
            Press(window, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal("False", publish.SelectedItem);
            return (title, token, publish);
        }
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

    private static Task WaitForPromptAsync(UiShellHandle shell, HostPromptCard card) => UiTestHost.WaitForAsync(() =>
        shell.ViewModel.SelectedRunspace?.PendingHostPrompt is { Kind: HostPromptKind.Structured } &&
        card.IsVisible && card.IsKeyboardFocusWithin);

    private static (HostPromptCard Card, TextBox Command, Button Send, Button Cancel) Controls(Window window)
    {
        var card = UiTestHost.FindRequiredDescendant<HostPromptCard>(window);
        return (card, UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox"),
            card.FindControl<Button>("HostPromptSend")!, card.FindControl<Button>("HostPromptStop")!);
    }

    private static T Field<T>(HostPromptCard card, string label) where T : Control =>
        Assert.Single(card.GetVisualDescendants().OfType<T>(), control =>
            control.IsEffectivelyVisible && AutomationProperties.GetName(control) == label);

    private static Rect BoundsInWindow(Control control, Window window) =>
        new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);

    private static bool Hits(Window window, Control control) =>
        window.InputHitTest(BoundsInWindow(control, window).Center) is Visual hit &&
        hit.GetSelfAndVisualAncestors().Contains(control);

    private static void Press(TopLevel window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }

    private static void Click(Window window, Control control)
    {
        var point = BoundsInWindow(control, window).Center;
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }
}
