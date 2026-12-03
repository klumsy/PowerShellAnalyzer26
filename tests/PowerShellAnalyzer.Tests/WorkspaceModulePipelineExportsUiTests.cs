using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceModulePipelineExportsUiTests
{
    [AvaloniaFact]
    public async Task AcceptsAValueFromThePublicHelperWithoutImportingItsPipelineLoader()
    {
        var token = TestContext.Current.CancellationToken;
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WorkspaceModuleFileListTests.WriteFixtureAsync(files, token,
            WorkspaceModulePipelineExportsTests.Loader + WorkspaceModulePipelineExportsTests.PipedExport);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        owner.AutoParse = false;
        window.Width = 1180;
        window.Height = 750;
        await owner.OpenFolderAsync(files.Root, token);
        await owner.OpenDocumentFromPathAsync(files.CallerPath, token);
        var caller = owner.SelectedDocument!;
        const string prefix = WorkspaceModulePipelineExportsTests.Import + "\n" +
            "#region @1 Read an observation from the public module\n" +
            "Network\\Get-PsaObservatoryReading -Batch 8 -Station ";
        const string suffix = " # Preserve this note when accepting a value.\n#endregion";
        caller.Text = prefix + "NoOld" + suffix;
        caller.CaretOffset = prefix.Length + 2;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        Assert.True(editor.FocusEditor());
        window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        window.KeyRelease(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen && editor.VisibleCompletionItems.Contains("'North Lab'"));
        Assert.Equal(["'North Lab'"], editor.VisibleCompletionItems);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "pipeline-module-intellisense.png", shell.ContentRoot)));

        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        await UiTestHost.WaitForAsync(() => caller.Text == prefix + "'North Lab'" + suffix);
        Assert.DoesNotContain(owner.Documents, document => document.SourcePath == files.ModulePath);
        Assert.DoesNotContain(owner.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count > 0);
    }
}
