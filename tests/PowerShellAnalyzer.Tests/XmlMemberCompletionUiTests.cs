using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class XmlMemberCompletionUiTests
{
    [AvaloniaFact]
    public async Task EditorCompletesSavedXmlAndRejectsStaleRowsWithoutRunningTheDraft()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        var xmlPath = Path.Combine(files.Root, "survey [local].xml");
        await File.WriteAllTextAsync(xmlPath, XmlMemberCompletionTests.Xml, token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, model) = (shell.Window, shell.ViewModel);
        window.Width = 1180;
        window.Height = 790;
        model.AutoParse = false;
        await model.OpenFolderAsync(files.Root, token);
        await model.OpenDocumentFromPathAsync(files.CallerPath, token);
        var doc = model.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        const string prefix = "#region @1 Survey inventory\n" +
            "[xml]$survey = (Get-Content -Raw -LiteralPath \"$PSScriptRoot/survey [local].xml\")\n" +
            "$survey.fleet.relay[1].Traffic.";
        const string suffix = " # Keep the comment.\n#endregion";
        var draft = prefix + "PeakOld" + suffix;
        doc.Text = draft;
        Assert.True(editor.FocusEditor());
        var buffer = UiTestHost.FindRequiredDescendant<TextEditor>(editor);
        buffer.CaretOffset = prefix.Length + 4;
        Assert.Equal(draft, buffer.Text);
        Assert.Equal(prefix.Length + 4, buffer.CaretOffset);
        await OpenAsync("PeakMbps");
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Contains("XML element in survey [local].xml", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-xml-member-intellisense.png", shell.ContentRoot)));

        await File.WriteAllTextAsync(xmlPath, XmlMemberCompletionTests.Xml.Replace("PeakMbps", "PeakKbps", StringComparison.Ordinal), token);
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !editor.IsCompletionWindowOpen);
        Assert.Equal(draft, doc.Text);
        await OpenAsync("PeakKbps");
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => doc.Text == prefix + "PeakKbps" + suffix);
        Assert.Equal("# On disk", await File.ReadAllTextAsync(files.CallerPath, token));
        Assert.DoesNotContain(model.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);

        async Task OpenAsync(string name)
        {
            Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen && editor.VisibleCompletionItems.Contains(name));
        }
    }

    [AvaloniaFact]
    public async Task ReplQuotesTheExactAttributeWithoutExecutingTheLine()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        const string prefix = """$survey = [xml] '<fleet><relay station-id="north"/></fleet>'; $survey.fleet.relay.""";
        const string suffix = " # Keep";
        command.Text = prefix + "staOld" + suffix;
        command.CaretIndex = prefix.Length + 3;
        Assert.True(command.Focus());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        var row = Assert.Single(runspace.CommandSuggestions, row => row.CompletionText == "'station-id'");
        Assert.StartsWith("XML attribute", row.Item.ToolTip);
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !popup.IsOpen && command.Text == prefix + "'station-id'" + suffix);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    private static void Press(MainWindow window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
