using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class CsvFieldCompletionUiTests
{
    [AvaloniaFact]
    public async Task EditorOffersWorkspaceCsvHeadingsAndRetiresATabAcceptanceAfterTheFileChanges()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        var csv = Path.Combine(files.Root, "readings.csv");
        await File.WriteAllTextAsync(csv, CsvFieldCompletionTests.Data, token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = 1200;
        window.Height = 820;
        owner.AutoParse = false;
        await owner.OpenFolderAsync(files.Root, token);
        await owner.OpenDocumentFromPathAsync(files.CallerPath, token);
        var doc = owner.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        const string prefix = """
            #region @1 Coastal relay survey
            Import-Csv -LiteralPath "$PSScriptRoot/readings.csv" |
                Where-Object -Property State -eq Ready |
                Select-Object -Property Zone,
            """;
        const string suffix = " # keep this comment\n#endregion";
        const string originalField = "'Relay''s ID'";
        var draft = prefix + "RelOld" + suffix;
        doc.Text = draft;
        doc.CaretOffset = prefix.Length + 3;
        Assert.True(editor.FocusEditor());

        await OpenAsync(originalField);
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Contains("CSV readings.csv", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "csv-field-intellisense.png", shell.ContentRoot)));
        await File.WriteAllTextAsync(csv, CsvFieldCompletionTests.Data.Replace("Relay's ID", "Relay Code", StringComparison.Ordinal), token);
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !editor.IsCompletionWindowOpen);
        Assert.Equal(draft, doc.Text);

        await OpenAsync("'Relay Code'");
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => doc.Text == prefix + "'Relay Code'" + suffix);
        Assert.DoesNotContain(owner.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);

        async Task OpenAsync(string field)
        {
            Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen && editor.VisibleCompletionItems.Contains(field));
        }
    }

    [AvaloniaFact]
    public async Task LiteralCsvCommandBarCompletionDoesNotSubmitTheReplDraft()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        const string prefix = "'Alder;42' | ConvertFrom-Csv -Delimiter ';' -Header 'Relay Station',SignalDb | Select-Object -Property ";
        command.Text = prefix + "RelOld # keep";
        command.CaretIndex = prefix.Length + 3;
        Assert.True(command.Focus());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        var row = Assert.Single(runspace.CommandSuggestions);
        Assert.True(CsvFieldCompletionTests.IsCsv(row.Item));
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
