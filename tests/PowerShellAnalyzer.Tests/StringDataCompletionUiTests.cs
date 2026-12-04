using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class StringDataCompletionUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditorCompletesAResourceKeyAndRefusesToInsertItAfterTheFileChanges(bool variables)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        const string filename = "fleet [north].strings";
        var resource = Path.Combine(files.Root, filename);
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(resource, StringDataCompletionTests.Data, token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, model) = (shell.Window, shell.ViewModel);
        window.Width = 1190;
        window.Height = 800;
        model.AutoParse = false;
        await model.OpenFolderAsync(files.Root, token);
        await model.OpenDocumentFromPathAsync(files.CallerPath, token);
        var doc = model.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var textEditor = UiTestHost.FindRequiredDescendant<TextEditor>(editor);
        const string inline = """
            #region @1 Fleet labels
            # Complete the stored key before running this region.
            $labels = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'fleet [north].strings') |
                ConvertFrom-StringData
            $labels[
            """;
        var prefix = variables
            ? inline.Replace("$labels = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'fleet [north].strings')",
                "$labelPath = Join-Path $PSScriptRoot 'fleet [north].strings'\n$labels = Get-Content -Raw -LiteralPath $labelPath",
                StringComparison.Ordinal)
            : inline;
        const string stale = "'HarOld'";
        const string suffix = "] # Preserve the remainder of the line.\n#endregion";
        var draft = prefix + stale + suffix;
        doc.Text = draft;
        Assert.True(editor.FocusEditor());
        textEditor.CaretOffset = prefix.Length + 4;

        await OpenAsync("'Harbor''s relay'");
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Contains(filename, details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window,
            variables ? "workspace-data-path-variable-intellisense.png" : "string-data-resource-intellisense.png", shell.ContentRoot)));

        await File.WriteAllTextAsync(resource, StringDataCompletionTests.Data.Replace("Harbor's relay", "Harbor's spare", StringComparison.Ordinal), token);
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !editor.IsCompletionWindowOpen);
        Assert.Equal(draft, doc.Text);

        await OpenAsync("'Harbor''s spare'");
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => doc.Text == prefix + "'Harbor''s spare'" + suffix);
        Assert.Equal("# On disk", await File.ReadAllTextAsync(files.CallerPath, token));
        Assert.DoesNotContain(model.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);

        async Task OpenAsync(string expected)
        {
            Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen && editor.VisibleCompletionItems.Contains(expected));
        }
    }

    [AvaloniaFact]
    public async Task CommandBarCompletesAQuotedStringDataKeyWithoutRunningTheCommand()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        const string prefix = "(ConvertFrom-StringData 'Harbor''s relay=North pier')[";
        const string suffix = "] # keep";
        command.Text = prefix + "'HarOld'" + suffix;
        command.CaretIndex = prefix.Length + 4;
        Assert.True(command.Focus());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        var row = Assert.Single(runspace.CommandSuggestions);
        Assert.True(StringDataCompletionTests.IsStringData(row.Item));
        Assert.Equal("'Harbor''s relay'", row.CompletionText);
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !popup.IsOpen && command.Text == prefix + "'Harbor''s relay'" + suffix);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    private static void Press(MainWindow window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
