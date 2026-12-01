using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class RequiresDirectiveCompletionUiTests
{
    [AvaloniaFact]
    public async Task EditorShowsDirectiveOptionsOnDashAndKeepsTheSuffixOnTab()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        var document = Assert.Single(shell.ViewModel.Documents);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        const string body = "\n\nfunction Get-RelayStatus {\n    [pscustomobject]@{ Station = 'North relay'; Status = 'Ready' }\n}\nGet-RelayStatus";
        const string first = "#requires ";
        document.Text = first + body;
        document.CaretOffset = first.Length;
        view.FocusEditor();

        window.KeyTextInput("-");
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems.Count == 4);
        Assert.Equal(["Modules", "PSEdition", "RunAsAdministrator", "Version"], view.VisibleCompletionItems);
        window.KeyTextInput("p");
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems.SequenceEqual(["PSEdition"]));
        Press(window, Key.Tab, PhysicalKey.Tab);
        const string edition = "#requires -PSEdition";
        Assert.Equal(edition + body, document.Text);
        Assert.Equal(edition.Length, editor.CaretOffset);

        window.KeyTextInput(" ");
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems.Count == 2);
        Assert.Equal(["Core", "Desktop"], view.VisibleCompletionItems);
        Press(window, Key.Escape, PhysicalKey.Escape);
        const string suffix = "ore -Version 7.7 # target baseline";
        editor.Document.Insert(editor.CaretOffset, suffix);
        editor.CaretOffset = edition.Length + 1;
        window.KeyTextInput("C");
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems.SequenceEqual(["Core"]));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "editor-requires-directive-700.png", shell.ContentRoot)));
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(edition + " C" + suffix + body, document.Text);
        Assert.Equal((edition + " Core").Length, editor.CaretOffset);
        Assert.False(view.IsCompletionWindowOpen);
    }

    [AvaloniaFact]
    public async Task CommandCompletionReplacesTheWholeDirectiveValueWithoutSubmitting()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        const string prefix = "#requires -PSEdition C";
        Assert.True(command.Focus());
        command.Text = prefix + "ore -Version 7.7";
        command.CaretIndex = prefix.Length;
        window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => popup.IsOpen && runspace.CommandSuggestions.Count == 1);
        Assert.Equal("Core", Assert.Single(runspace.CommandSuggestions).CompletionText);
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal("#requires -PSEdition Core -Version 7.7", command.Text);
        Assert.Equal("#requires -PSEdition Core".Length, command.CaretIndex);
        Assert.False(runspace.IsBusy);
        Assert.False(popup.IsOpen);
    }

    private static void Press(Window window, Key key, PhysicalKey physicalKey) =>
        window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
}
