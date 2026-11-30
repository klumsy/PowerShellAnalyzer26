using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaloniaEdit;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class InteractiveSnippetUiTests
{
    [AvaloniaFact]
    public async Task MenuInsertsLinkedFieldsAndTabNavigationLeavesRunnableCode()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        window.Width = 1100;
        var document = vm.SelectedDocument!;
        document.Text = "# Station briefing\n# replace this";
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        var badge = UiTestHost.FindRequiredDescendant<TextBlock>(window, "SnippetModeStatus");
        await UiTestHost.WaitForAsync(() => editor.Text == document.Text);
        Assert.True(editor.TextArea.Focus());
        var selection = editor.Text.IndexOf('#', 1);
        editor.Select(selection, editor.Text.Length - selection);

        await InsertAsync(window, editor);
        Assert.True(badge.IsEffectivelyVisible);
        Assert.Equal("Get-StationReading", editor.SelectedText);
        Assert.StartsWith("# Station briefing\nfunction Get-StationReading", document.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("replace this", document.Text, StringComparison.Ordinal);

        window.KeyTextInput("Get-HarborReading");
        Assert.Contains("\nGet-HarborReading -StationName", editor.Text, StringComparison.Ordinal);
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal("StationName", editor.SelectedText);
        Press(window, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Equal("Get-HarborReading", editor.SelectedText);
        Press(window, Key.Tab, PhysicalKey.Tab);
        window.KeyTextInput("Site");
        Assert.Contains("param([string]$Site)", editor.Text, StringComparison.Ordinal);
        Assert.Contains("Station = $Site", editor.Text, StringComparison.Ordinal);
        Assert.Contains("Get-HarborReading -Site", editor.Text, StringComparison.Ordinal);
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal("North Ridge", editor.SelectedText);
        window.KeyTextInput("Harbor West");
        await UiTestHost.WaitForAsync(() => document.ParseSummary == "Parse succeeded." && !document.HasParseIssues);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "editor-interactive-snippet.png", shell.ContentRoot)));

        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.False(badge.IsEffectivelyVisible);
        Assert.Equal(editor.Text.Length, editor.CaretOffset);
        Assert.Equal(0, editor.SelectionLength);
        await vm.RunDocumentCommand.ExecuteAsync(null);
        var runspace = Assert.Single(vm.Runspaces);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 1 &&
            runspace.ConsoleTranscript.Contains("Harbor West", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task EscapeLeavesTextAndUndoRemovesTheWholeInsertion()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var document = shell.ViewModel.SelectedDocument!;
        const string original = "# Replace this line\n";
        document.Text = original;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        var badge = UiTestHost.FindRequiredDescendant<TextBlock>(window, "SnippetModeStatus");
        await UiTestHost.WaitForAsync(() => editor.Text == original);
        editor.Select(0, original.Length);
        await InsertAsync(window, editor);
        Assert.NotEqual(original, editor.Text);
        var inserted = editor.Text;

        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.Equal(inserted, editor.Text);
        Assert.False(badge.IsEffectivelyVisible);
        Assert.Equal(0, editor.SelectionLength);
        Press(window, Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        Assert.Equal(original, editor.Text);

        editor.Select(0, original.Length);
        await InsertAsync(window, editor);
        var commandBox = UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox");
        Assert.True(commandBox.Focus());
        Assert.False(badge.IsEffectivelyVisible);
        Assert.True(editor.TextArea.Focus());
        editor.CaretOffset = editor.Text.Length;
        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.True(editor.Text.Length > inserted.Length);
    }

    private static async Task InsertAsync(Window window, TextEditor editor)
    {
        var menu = window.FindControl<MenuItem>("InsertSnippetMenuItem")!;
        await UiTestHost.WaitForAsync(() => menu.Items.OfType<MenuItem>().Any(IsExample));
        menu.Items.OfType<MenuItem>().Single(IsExample).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UiTestHost.WaitForAsync(() => editor.TextArea.IsFocused && editor.SelectedText == "Get-StationReading");

        static bool IsExample(MenuItem item) => item.Tag is SnippetDefinition { Name: "ReadingFunction" };
    }

    private static void Press(Window window, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None) =>
        window.KeyPress(key, modifiers, physicalKey, null);
}
