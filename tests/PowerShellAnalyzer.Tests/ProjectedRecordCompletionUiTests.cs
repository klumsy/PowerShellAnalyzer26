using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ProjectedRecordCompletionUiTests
{
    [AvaloniaFact]
    public async Task EditorAcceptsAnAliasedNestedFieldAndKeepsTheRestOfTheLine()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = 1240;
        window.Height = 850;
        owner.AutoParse = false;
        var doc = owner.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var prefix = "#region @1 Harbor relay survey\n" + ProjectedRecordCompletionTests.Producer +
            "$view = Get-StationSurvey | Select-Object Name, @{N='Stats'; E={$_.Link}}\n$view.Stats.";
        const string suffix = " # Kept the original nested record\n#endregion";
        doc.Text = prefix + "SigOld" + suffix;
        doc.CaretOffset = prefix.Length + 3;
        Assert.True(editor.FocusEditor());

        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen && editor.VisibleCompletionItems.Contains("'Signal Strength'"));
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Contains("Projected record output", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "projected-record-intellisense.png", shell.ContentRoot)));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => doc.Text == prefix + "'Signal Strength'" + suffix);
        Assert.DoesNotContain(owner.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task ReplAcceptsAnExpandedPropertyWithoutSubmittingTheCommand()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        const string prefix = """
            ('{"Link":{"Signal Strength":-38}}' | ConvertFrom-Json | Select-Object -ExpandProperty Link).
            """;
        const string suffix = " # keep the draft";
        command.Text = prefix + "SigOld" + suffix;
        command.CaretIndex = prefix.Length + 3;
        Assert.True(command.Focus());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.True(ProjectedRecordCompletionTests.IsProjected(Assert.Single(runspace.CommandSuggestions).Item));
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
