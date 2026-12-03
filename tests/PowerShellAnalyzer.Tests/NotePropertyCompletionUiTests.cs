using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class NotePropertyCompletionUiTests
{
    [AvaloniaFact]
    public async Task EditorCompletesANestedAddedFieldAndPreservesASiblingAccess()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = 1240;
        window.Height = 830;
        owner.AutoParse = false;
        var doc = owner.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var demo = await File.ReadAllTextAsync(Path.Combine(TestPaths.FindRepoRoot(), "scripts", "66zi-Note-Property-IntelliSense-Demo.ps1"),
            TestContext.Current.CancellationToken);
        var before = "$relay.Signal.'Signal Strength'";
        var preview = demo.Replace(before, "$relay.Signal.SigOld", StringComparison.Ordinal);
        doc.Text = preview;
        doc.CaretOffset = preview.IndexOf(".SigOld", StringComparison.Ordinal) + ".Sig".Length;
        Assert.True(editor.FocusEditor());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen && editor.VisibleCompletionItems.Contains("'Signal Strength'"));
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Contains("Note property output", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "note-property-intellisense.png", shell.ContentRoot)));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => doc.Text == demo);
        Assert.DoesNotContain(owner.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task ReplCompletesANoteThroughPassThruWithoutSubmittingTheDraft()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        const string prefix = "([pscustomobject]@{} | Add-Member -NotePropertyName 'Relay Score' -NotePropertyValue 12 -PassThru).";
        const string suffix = " # retain this draft";
        command.Text = prefix + "RelOld" + suffix;
        command.CaretIndex = prefix.Length + 3;
        Assert.True(command.Focus());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.True(NotePropertyCompletionTests.IsNote(Assert.Single(runspace.CommandSuggestions).Item));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !popup.IsOpen && command.Text == prefix + "'Relay Score'" + suffix);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    private static void Press(MainWindow window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
