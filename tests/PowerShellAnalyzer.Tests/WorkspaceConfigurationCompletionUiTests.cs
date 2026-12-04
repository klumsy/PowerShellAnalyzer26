using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceConfigurationCompletionUiTests
{
    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task EditorShowsTheDataSourceAndRejectsStaleFileCandidates(bool json, bool joined)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var filename = json ? "fleet [dev].json" : "fleet [dev].psd1";
        var path = Path.Combine(files.Root, filename);
        var token = TestContext.Current.CancellationToken;
        var data = json ? WorkspaceConfigurationCompletionTests.Json : WorkspaceConfigurationCompletionTests.Data;
        await File.WriteAllTextAsync(path, data, token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1180;
        window.Height = 790;
        vm.AutoParse = false;
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(files.CallerPath, token);
        var doc = vm.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var dataPath = joined ? $"(Join-Path $PSScriptRoot '{filename}')" :
            json ? "\"$PSScriptRoot/" + filename + "\"" : "'" + path.Replace("'", "''", StringComparison.Ordinal) + "'";
        var read = json ? $"Get-Content -Raw -LiteralPath {dataPath} |\n    ConvertFrom-Json -AsHashtable"
            : $"Import-PowerShellDataFile -LiteralPath {dataPath}";
        var prefix = $"#region @1 Deployment settings\n$config = {read}\n$config.Deployment[";
        const string suffix = "] # Keep the suffix and comment.\n#endregion";
        var draft = prefix + "'RelOld'" + suffix;
        doc.Text = draft;
        Assert.True(editor.FocusEditor());
        var textEditor = UiTestHost.FindRequiredDescendant<TextEditor>(editor);
        textEditor.CaretOffset = prefix.Length + 4;
        Assert.Equal(draft, textEditor.Text);

        await OpenAsync("'Relay Station'");
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Contains(filename, details.FindControl<TextBlock>("CandidateDetails")!.Text);
        if (json)
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, joined
                ? "workspace-joined-data-intellisense.png" : "workspace-json-configuration-intellisense.png", shell.ContentRoot)));

        await File.WriteAllTextAsync(path, data.Replace("Relay Station", "Relay Cluster", StringComparison.Ordinal), token);
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !editor.IsCompletionWindowOpen);
        Assert.Equal(draft, doc.Text);

        await OpenAsync("'Relay Cluster'");
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => doc.Text == prefix + "'Relay Cluster'" + suffix);
        Assert.Equal("# On disk", await File.ReadAllTextAsync(files.CallerPath, token));
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);

        async Task OpenAsync(string expected)
        {
            Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen && editor.VisibleCompletionItems.Contains(expected));
        }

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }
}
