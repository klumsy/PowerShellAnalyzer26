using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class SourceRecordOutputUiTests
{
    [AvaloniaFact]
    public async Task ModuleRecordPopupAcceptsAnExactQuotedFieldAndRejectsAnEditedModule()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(files.ModulePath, SourceRecordOutputCompletionTests.ModuleProducer, token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, model) = (shell.Window, shell.ViewModel);
        window.Width = 1200;
        window.Height = 760;
        model.AutoParse = false;
        await model.OpenFolderAsync(files.Root, token);
        await model.OpenDocumentFromPathAsync(files.CallerPath, token);
        var caller = model.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        const string prefix = "Import-Module -Name \"$PSScriptRoot/Route.psm1\"\n\n" +
            "#region @1 Telemetry\nGet-PsaTowerReading |\n    Sort-Object -Property Zone |\n    Select-Object -Property Zone,";
        const string suffix = " # preserve the annotation\n#endregion";
        const string field = "'Relay''s Station'";
        const string draft = prefix + "RelOld" + suffix;
        SetDraft();
        await CompleteAsync(field);
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Contains("Source record output: Route.psm1", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-record-output-completion.png", shell.ContentRoot)));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => caller.Text == prefix + field + suffix);
        Assert.Equal(prefix.Length + field.Length, caller.CaretOffset);

        SetDraft();
        await CompleteAsync(field);
        await File.WriteAllTextAsync(files.ModulePath,
            SourceRecordOutputCompletionTests.ModuleProducer.Replace("Relay''s Station", "Relay District", StringComparison.Ordinal), token);
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !editor.IsCompletionWindowOpen);
        Assert.Equal(draft, caller.Text);
        await CompleteAsync("'Relay District'");
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => caller.Text == prefix + "'Relay District'" + suffix);
        Assert.DoesNotContain(model.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);

        void SetDraft()
        {
            caller.Text = draft;
            caller.CaretOffset = prefix.Length + 3;
            Assert.True(editor.FocusEditor());
        }

        async Task CompleteAsync(string candidate)
        {
            Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen && editor.VisibleCompletionItems.Contains(candidate));
        }
    }

    [AvaloniaFact]
    public async Task CommandBarAcceptsARecordFieldWithoutSubmittingTheDraft()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var input = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        const string prefix = "function Get-PsaProbe { [pscustomobject]@{ 'Relay Station' = 3 } }; " +
            "Get-PsaProbe | Sort-Object -Property 'Relay Station' | Select-Object -Property ";
        const string suffix = " # keep";
        input.Text = prefix + "RelTypo" + suffix;
        input.CaretIndex = prefix.Length + 3;
        Assert.True(input.Focus());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        var selected = Assert.Single(runspace.CommandSuggestions);
        Assert.Equal("'Relay Station'", selected.CompletionText);
        Assert.NotNull(selected.Item.SourceDiskWitness);
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => input.Text == prefix + "'Relay Station'" + suffix && !popup.IsOpen);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    private static void Press(MainWindow window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
