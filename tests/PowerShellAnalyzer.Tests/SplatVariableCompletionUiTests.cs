using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class SplatVariableCompletionUiTests
{
    private const string Definition = "$aaStationOptions = @{ Path = 'station-notes.txt'; Force = $true }\n";
    private const string Command = "Get-Item ";
    private const string Suffix = " | Out-String # keep the pipeline";
    private const string Name = "@aaStationOptions";

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TypingSplatSigilOpensVariablesAndTabDoesNotSubmitTheDraft(bool editorSurface)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var window = shell.Window;
        window.Width = 1000;
        window.Height = 680;
        var document = Assert.Single(shell.ViewModel.Documents);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var box = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        var start = editorSurface ? Definition + Command : Command;
        if (editorSurface)
        {
            document.Text = start + Suffix;
            Assert.True(view.FocusEditor());
            editor.CaretOffset = start.Length;
        }
        else
        {
            runspace.CommandText = Definition.TrimEnd();
            await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
            Assert.True(box.Focus());
            box.Text = start + Suffix;
            box.CaretIndex = start.Length;
            await UiTestHost.WaitForAsync(() => !shell.ViewModel.IsCommandCompletionRefreshPending);
        }

        var commands = runspace.TranscriptBlocks.Count(block => block.HasCommandText);
        window.KeyTextInput("@");
        await UiTestHost.WaitForAsync(() => IsOpen() && Names().Contains(Name));
        Assert.Equal(start + "@" + Suffix, ReadText());
        var target = Array.IndexOf(Names(), Name);
        for (var i = 0; i < target; ++i)
        {
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        }
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window,
            editorSurface ? "editor-splat-variable-completion.png" : "command-splat-variable-completion.png", shell.ContentRoot)));
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.Equal(start + Name + Suffix, ReadText());
        Assert.Equal(start.Length + Name.Length, editorSurface ? editor.CaretOffset : box.CaretIndex);
        Assert.False(IsOpen());
        Assert.Equal(commands, runspace.TranscriptBlocks.Count(block => block.HasCommandText));

        bool IsOpen() => editorSurface ? view.IsCompletionWindowOpen : popup.IsOpen;
        string ReadText() => editorSurface ? document.Text : box.Text!;
        string[] Names() => editorSurface ? view.VisibleCompletionItems.ToArray() :
            runspace.CommandSuggestions.Select(row => row.CompletionText).ToArray();
    }

    [AvaloniaTheory]
    [InlineData("(")]
    [InlineData("{")]
    [InlineData("'")]
    [InlineData("\"")]
    public async Task TypingALiteralOpenerDoesNotAcceptASplatVariable(string opener)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        document.Text = Definition + Command;
        document.CaretOffset = document.Text.Length;
        Assert.True(view.FocusEditor());
        shell.Window.KeyTextInput("@");
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems.Contains(Name));
        shell.Window.KeyTextInput(opener);
        Assert.Equal(Definition + Command + "@" + opener, document.Text);
        await UiTestHost.WaitForAsync(() => !view.VisibleCompletionItems.Contains(Name));
    }
}
