using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class CommandHistoryUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SearchRecallsTheExactCommandWithoutExecutingAndDownRestoresTheDraft(bool useMacModifier)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        const string older = "[pscustomobject]@{ Site = 'North Ridge'; Reading = 42 }";
        const string newer = "[pscustomobject]@{ Site = 'North Harbor'; Reading = 19 }";
        const string other = "Get-Date -Format o";
        await Submit(vm, older);
        await Submit(vm, newer);
        await Submit(vm, other);

        const string draft = "Get-Process | Select-Object -First";
        const int caret = 11;
        var box = CommandBox(window);
        Assert.True(box.Focus());
        box.Text = draft;
        box.CaretIndex = caret;
        Press(window, Key.Up, PhysicalKey.ArrowUp);
        Assert.Equal(other, box.Text);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(draft, box.Text);
        Assert.Equal(caret, box.CaretIndex);

        var before = runspace.LatestExecutionRequestId;
        var transcriptCount = runspace.TranscriptBlocks.Count;
        window.KeyPress(Key.R, RawInputModifiers.Alt |
            (useMacModifier ? RawInputModifiers.Meta : RawInputModifiers.Control), PhysicalKey.R, null);
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<CommandHistoryWindow>().Any());
        var first = Picker(window);
        var query = first.FindControl<TextBox>("HistoryQuery")!;
        var list = first.FindControl<ListBox>("HistoryResults")!;
        Assert.True(query.IsFocused);
        query.Text = "not a command";
        Assert.Empty(list.Items);
        Press(first, Key.Enter, PhysicalKey.Enter);
        Assert.True(first.IsVisible);
        query.Text = "nOrTh";
        Assert.Equal(new[] { newer, older }, list.Items.Cast<CommandHistoryEntry>().Select(entry => entry.Text));
        Press(first, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(older, first.FindControl<TextBox>("HistoryPreview")!.Text);
        if (!useMacModifier)
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(first, "command-history-search.png", shell.ContentRoot)));
        Press(first, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !first.IsVisible && box.IsFocused && box.Text == older);
        Assert.Equal(older.Length, box.CaretIndex);
        Assert.Equal(before, runspace.LatestExecutionRequestId);
        Assert.Equal(transcriptCount, runspace.TranscriptBlocks.Count);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(draft, box.Text);
        Assert.Equal(caret, box.CaretIndex);

        OpenFromMenu(window);
        var cancelled = Picker(window);
        Press(cancelled, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !cancelled.IsVisible && box.IsFocused);
        Assert.Equal(draft, box.Text);
        Assert.Equal(caret, box.CaretIndex);
    }

    [AvaloniaFact]
    public async Task SearchNeverCrossesRunspacesOrReplacesANewerCommandDraft()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        var first = vm.SelectedRunspace!;
        await Submit(vm, "'first only'");
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var second = vm.SelectedRunspace!;
        await Submit(vm, "'second only'");
        first.CommandText = "first draft";
        second.CommandText = "second draft";

        OpenFromMenu(window);
        var stale = Picker(window);
        var list = stale.FindControl<ListBox>("HistoryResults")!;
        Assert.Equal("'second only'", Assert.IsType<CommandHistoryEntry>(Assert.Single(list.Items)).Text);
        second.CommandText = "a newer draft";
        Press(stale, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !stale.IsVisible &&
            vm.StatusText.StartsWith("The command, history, or debugger context changed", StringComparison.Ordinal));
        Assert.Equal("a newer draft", second.CommandText);

        OpenFromMenu(window);
        var switching = Picker(window);
        vm.SelectedRunspace = first;
        Assert.False(switching.IsVisible);
        Assert.Equal("first draft", first.CommandText);
        OpenFromMenu(window);
        var current = Picker(window);
        Assert.Equal("'first only'", Assert.IsType<CommandHistoryEntry>(
            Assert.Single(current.FindControl<ListBox>("HistoryResults")!.Items)).Text);
        current.Close();
        Assert.Equal("a newer draft", second.CommandText);
    }

    [AvaloniaFact]
    public async Task DebugConsoleFilterShowsOnlyAcceptedDebuggerCommandsAndRecallDoesNotAdvanceTheStop()
    {
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        var runspace = vm.SelectedRunspace!;
        await Submit(vm, "'ordinary command'");
        // Submission returns when the native pipeline is admitted, not when the UI sees completion.
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ConsoleTranscript.Contains("ordinary command", StringComparison.Ordinal));
        var source = TestPaths.GetFixturePath("debug-console.ps1");
        await vm.OpenDocumentFromPathAsync(source, token);
        await runspace.Session.AddLineBreakpointAsync(source, 7, cancellationToken: token);
        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.CurrentDebuggerStop?.Line == 7);
        var stop = runspace.CurrentDebuggerStop;
        const string expression = "'debug history marker'";
        await Submit(vm, expression);
        Assert.Same(stop, runspace.CurrentDebuggerStop);

        var box = CommandBox(window);
        const string draft = "Get-Variable -Name";
        Assert.True(box.Focus());
        box.Text = draft;
        var count = runspace.TranscriptBlocks.Count;
        window.KeyPress(Key.R, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.R, null);
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<CommandHistoryWindow>().Any());
        var picker = Picker(window);
        var filter = picker.FindControl<ComboBox>("HistorySource")!;
        filter.SelectedIndex = 2;
        var entry = Assert.IsType<CommandHistoryEntry>(Assert.Single(picker.FindControl<ListBox>("HistoryResults")!.Items));
        Assert.True(entry.IsDebugger);
        Assert.Equal(expression, entry.Text);
        Press(picker, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !picker.IsVisible && box.IsFocused && box.Text == expression);
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.Equal(count, runspace.TranscriptBlocks.Count);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(draft, box.Text);
        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
    }

    private static TextBox CommandBox(Window window) => UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox");

    private static void OpenFromMenu(Window window) =>
        window.FindControl<MenuItem>("CommandHistoryMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static CommandHistoryWindow Picker(Window window) => Assert.Single(window.OwnedWindows.OfType<CommandHistoryWindow>());

    private static async Task Submit(MainWindowViewModel viewModel, string text)
    {
        viewModel.SelectedRunspace!.CommandText = text;
        await viewModel.RunCommandCommand.ExecuteAsync(null);
    }

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        if (window.IsVisible) window.KeyRelease(key, modifiers, physical, null);
    }
}
