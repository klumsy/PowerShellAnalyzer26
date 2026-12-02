using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceOutputTypeCompletionUiTests
{
    [AvaloniaFact]
    public async Task PipelineCompletionUsesAnUnopenedModuleAndTabRechecksItBeforeEditing()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(files.ModulePath, WorkspaceOutputTypeCompletionTests.Definition, token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1120;
        window.Height = 770;
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(files.CallerPath, token);
        var document = vm.SelectedDocument!;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        const string prefix = WorkspaceOutputTypeCompletionTests.Import + "Get-PsaRouteStatus | Select-Object -Property Name,";
        const string suffix = " # preserve this";
        const string draft = prefix + "ExtTypo" + suffix;
        document.Text = draft;
        document.CaretOffset = prefix.Length + 3;
        Assert.True(view.FocusEditor());
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => view.VisibleCompletionItems.Contains("Extension") &&
            window.GetVisualDescendants().OfType<CompletionCandidateRow>().Any(row => row.Bounds.Width > 0));
        Assert.Equal("Extension", Assert.Single(view.VisibleCompletionItems));
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Contains("Declared output: Route.psm1", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-output-type-completion.png", shell.ContentRoot)));
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => document.Text == prefix + "Extension" + suffix);
        Assert.DoesNotContain(vm.Documents, open => open.SourcePath == files.ModulePath);
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);

        document.Text = draft;
        document.CaretOffset = prefix.Length + 3;
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => view.VisibleCompletionItems.Contains("Extension"));
        await File.WriteAllTextAsync(files.ModulePath, WorkspaceOutputTypeCompletionTests.Definition.Replace(
            "System.IO.FileInfo", "System.DateTime", StringComparison.Ordinal), token);
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !view.IsCompletionWindowOpen);
        Assert.Equal(draft, document.Text);

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }
}
