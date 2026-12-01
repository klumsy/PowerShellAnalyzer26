using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class UsingPreambleCompletionUiTests
{
    [AvaloniaFact]
    public async Task SpaceCompletesThePreambleAboveAnExistingScriptAndTheSdkUsesItsNamespace()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 850;
        window.Height = 650;
        var doc = Assert.Single(shell.ViewModel.Documents);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        const string before = "# Report assembly\nusing";
        const string body = "\n\n#region @1 Compose report\n[StringB]::new()\n#endregion";
        doc.Text = before + body;
        doc.CaretOffset = before.Length;
        view.FocusEditor();
        window.KeyTextInput(" ");
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems.Count == 4);
        Assert.Equal(["assembly", "module", "namespace", "type"], view.VisibleCompletionItems);
        window.KeyTextInput("n");
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems.SequenceEqual(["namespace"]));
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(before + " namespace" + body, doc.Text);

        window.KeyTextInput(" ");
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems.Contains("System"));
        Assert.Equal(before + " namespace " + body, doc.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "editor-using-namespace-roots.png", shell.ContentRoot)));
        foreach (var symbol in "System.Te")
        {
            window.KeyTextInput(symbol.ToString());
        }
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems.FirstOrDefault() == "System.Text");
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(before + " namespace System.Text" + body, doc.Text);
        editor.CaretOffset = doc.Text.IndexOf(']');
        window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems.FirstOrDefault() == "StringBuilder");
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(before + " namespace System.Text" + body.Replace("StringB", "StringBuilder", StringComparison.Ordinal), doc.Text);
        Assert.False(view.IsCompletionWindowOpen);
    }

    [AvaloniaFact]
    public async Task CommandBarInsertsANativeRootWithoutReplacingAnExistingComment()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        const string prefix = "using namespace ";
        const string suffix = " # leave unchanged";
        Assert.True(command.Focus());
        command.Text = prefix + suffix;
        command.CaretIndex = prefix.Length;
        window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => popup.IsOpen && runspace.CommandSuggestions.Any(row => row.CompletionText == "System"));
        var index = Array.FindIndex(runspace.CommandSuggestions.ToArray(), row => row.CompletionText == "System");
        for (var i = 0; i < index; i++)
        {
            Press(window, Key.Down, PhysicalKey.ArrowDown);
        }
        Assert.Equal("System", runspace.SelectedCommandSuggestion?.CompletionText);
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(prefix + "System" + suffix, command.Text);
        Assert.Equal((prefix + "System").Length, command.CaretIndex);
        Assert.False(runspace.IsBusy);
        Assert.False(popup.IsOpen);
    }

    private static void Press(Window window, Key key, PhysicalKey physical) =>
        window.KeyPress(key, RawInputModifiers.None, physical, null);
}
