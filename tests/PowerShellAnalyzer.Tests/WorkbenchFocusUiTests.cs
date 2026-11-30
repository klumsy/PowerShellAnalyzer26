using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkbenchFocusUiTests
{
    [AvaloniaFact]
    public async Task ControlETogglesEditorAndCommandFocusWithoutSubmittingOrLosingDrafts()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var document = Assert.Single(shell.ViewModel.Documents);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        var command = UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox");
        const string source = "Write-Output 'editor draft'";
        const string commandDraft = "throw 'must not run when changing focus'";
        editor.Text = source;
        command.Text = commandDraft;
        Assert.True(editor.TextArea.Focus());
        editor.Select(14, 6);
        var selection = (editor.SelectionStart, editor.SelectionLength, editor.CaretOffset);
        Assert.True(document.IsDirty);
        Assert.Equal(6, selection.SelectionLength);

        Press(Key.E, PhysicalKey.E);
        Assert.True(command.IsFocused);
        Press(Key.E, PhysicalKey.E);
        Assert.True(editor.TextArea.IsFocused);
        Assert.Equal(selection, (editor.SelectionStart, editor.SelectionLength, editor.CaretOffset));

        Press(Key.P, PhysicalKey.P);
        Assert.True(command.IsFocused);
        Assert.Equal(commandDraft, command.Text);
        Assert.Equal(commandDraft, runspace.CommandText);
        Assert.Equal(source, document.Text);
        Assert.True(document.IsDirty);
        Assert.False(runspace.IsBusy);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
        Assert.Empty(runspace.ResultRows);

        void Press(Key key, PhysicalKey physicalKey)
        {
            window.KeyPress(key, RawInputModifiers.Control, physicalKey, null);
            window.KeyRelease(key, RawInputModifiers.Control, physicalKey, null);
        }
    }
}
