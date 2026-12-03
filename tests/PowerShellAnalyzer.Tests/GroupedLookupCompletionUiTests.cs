using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class GroupedLookupCompletionUiTests
{
    [AvaloniaFact]
    public async Task EditorCompletesAnEscapedKeyWithoutDamagingTheIndexedRecord()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = 1240;
        window.Height = 810;
        owner.AutoParse = false;
        var document = owner.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var prefix = "#region @1 Coastal relay lookup\n" + GroupedLookupCompletionTests.Assignment + "\n$lookup[";
        const string suffix = "][0].Relay # Preserve the row lookup\n#endregion";
        document.Text = prefix + "'FisOld'" + suffix;
        document.CaretOffset = prefix.Length + 4;
        Assert.True(editor.FocusEditor());

        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen && editor.VisibleCompletionItems.Contains("'Fisher''s Point'"));
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Contains("Grouped lookup output", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "grouped-lookup-intellisense.png", shell.ContentRoot)));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => document.Text == prefix + "'Fisher''s Point'" + suffix);
        Assert.DoesNotContain(owner.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task ReplCompletesTheSelectedGroupsExactRecordWithoutRunningTheDraft()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        const string prefix = """
            (@([pscustomobject]@{Zone='Cove'; Link=@{Frequency=28}},[pscustomobject]@{Zone='Bay'; Link=@{'Signal Strength'=-42}}) | Group-Object Zone -AsHashTable)['Bay'][0].Link.
            """;
        const string suffix = " # keep the draft";
        command.Text = prefix + "SigOld" + suffix;
        command.CaretIndex = prefix.Length + 3;
        Assert.True(command.Focus());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.True(GroupedLookupCompletionTests.IsLookup(Assert.Single(runspace.CommandSuggestions).Item));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !popup.IsOpen && command.Text == prefix + "'Signal Strength'" + suffix);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    private static void Press(MainWindow window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
