using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ForEachRecordCompletionUiTests
{
    [AvaloniaFact]
    public async Task EditorAndReplAcceptLoopOutputFieldsWithoutRunningTheDraft()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, model) = (shell.Window, shell.ViewModel);
        window.Width = 1120;
        window.Height = 800;
        model.AutoParse = false;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var doc = model.SelectedDocument!;
        var beginning = "#region @1 Collect survey readings\n" + ForEachRecordCompletionTests.Assignment + "\n\n$report[1].Reading.";
        const string suffix = " # read only the recorded field\n#endregion";
        doc.Text = beginning + "SigTypo" + suffix;
        doc.CaretOffset = beginning.Length + 3;
        Assert.True(editor.FocusEditor());
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen && editor.VisibleCompletionItems.Contains("SignalDb"));
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Contains("draft foreach assignment", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "foreach-record-output-intellisense.png", shell.ContentRoot)));
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => doc.Text == beginning + "SignalDb" + suffix);

        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        var runspace = model.SelectedRunspace!;
        var draft = ForEachRecordCompletionTests.Assignment + "\n$report | Select-Object -Property ";
        command.Text = draft + "RelTypo # keep";
        command.CaretIndex = draft.Length + 3;
        Assert.True(command.Focus());
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen && runspace.CommandSuggestions.Any(row =>
            row.CompletionText == "'Relay Station'" && row.Item.SourceDiskWitness is not null));
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !popup.IsOpen && command.Text == draft + "'Relay Station' # keep");
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }
}
