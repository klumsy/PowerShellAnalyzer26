using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class GroupedRecordCompletionUiTests
{
    [AvaloniaFact]
    public async Task EditorCompletesAnOriginalGroupMemberWithoutExecutionAndKeepsTheSuffix()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = 1200;
        window.Height = 820;
        owner.AutoParse = false;
        var doc = owner.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        const string access = "$groups = Get-SurveyRelay | Group-Object -Property Zone\n$groups[0].Group[0].";
        var prefix = "#region @1 Coastal and harbor relays\n" + GroupedRecordCompletionTests.Producer + access;
        const string suffix = " # Original record inside the group\n#endregion";
        doc.Text = prefix + "RelOld" + suffix;
        doc.CaretOffset = prefix.Length + 3;
        Assert.True(editor.FocusEditor());

        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen && editor.VisibleCompletionItems.Contains("'Relay Station'"));
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Contains("Grouped record output", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "grouped-record-intellisense.png", shell.ContentRoot)));

        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => doc.Text == prefix + "'Relay Station'" + suffix);
        Assert.DoesNotContain(owner.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task CommandBarCompletesAnExpandedGroupWithoutSubmittingTheDraft()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        const string prefix = """
            '{"Zone":"Harbor","Relay Station":"Pier"}' | ConvertFrom-Json | Group-Object Zone | Select-Object -ExpandProperty Group | Select-Object
            """ + " ";
        command.Text = prefix + "RelOld # keep";
        command.CaretIndex = prefix.Length + 3;
        Assert.True(command.Focus());

        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.True(GroupedRecordCompletionTests.IsGroup(Assert.Single(runspace.CommandSuggestions).Item));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !popup.IsOpen && command.Text == prefix + "'Relay Station' # keep");
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    private static void Press(MainWindow window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
