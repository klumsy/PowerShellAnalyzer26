using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceScriptModuleRequirementsUiTests
{
    [AvaloniaTheory]
    [InlineData("requirement")]
    [InlineData("import")]
    [InlineData("nested-using")]
    [InlineData("nested-import")]
    [InlineData("nested-assigned-import")]
    public async Task RelativeModuleBindingRetiresTheOpenCandidateOnLocationChangeAndNavigatesAfterRestore(string layout)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        var leaf = await WorkspaceModuleRequirementsTests.WriteFixtureAsync(files, token);
        var elsewhere = Directory.CreateDirectory(Path.Combine(files.Root, "Elsewhere")).FullName;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = layout.StartsWith("nested-", StringComparison.Ordinal) ? 1280 : 1100;
        window.Height = 730;
        vm.AutoParse = false;
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(files.CallerPath, token);
        var session = Assert.IsType<PowerShellSession>(vm.SelectedRunspace!.Session);
        await WorkspaceScriptModuleRequirementsTests.SetLocationAsync(session, files.Root);
        var document = vm.SelectedDocument!;
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
        var (preamble, footer, capture) = layout switch
        {
            "nested-using" => ("using module @{ ModuleName = './Network.psd1'; RequiredVersion = '1.0.0' }\r\n\r\n" +
                "function Invoke-Survey {\r\n    ", "\r\n}\r\nInvoke-Survey", "workspace-nested-using"),
            "nested-import" => ("Import-Module './Core/SurveyTelemetry.psd1'\r\n\r\nfunction Invoke-Survey {\r\n    ",
                "\r\n}\r\nInvoke-Survey", "workspace-inherited-import"),
            "nested-assigned-import" => ("$modulePath = './Core/SurveyTelemetry.psd1'\r\nImport-Module -Name $modulePath\r\n\r\n" +
                "function Invoke-Survey {\r\n    ", "\r\n}\r\nInvoke-Survey", "workspace-assigned-relative-import"),
            "import" => ("Import-Module './Core/SurveyTelemetry.psd1'\r\n\r\n", "", "workspace-relative-import"),
            _ => (WorkspaceScriptModuleRequirementsTests.Relative + "\r\n\r\n", "", "workspace-script-requirement")
        };
        var prefix = preamble + WorkspaceScriptModuleRequirementsTests.Module + "\\" + WorkspaceScriptModuleRequirementsTests.Command + " -Station Nor";
        var suffix = "thTypo # keep the comment" + footer;
        document.Text = prefix + suffix;
        document.CaretOffset = prefix.Length;
        Assert.True(editorView.FocusEditor());
        await OpenCompletionAsync();
        await WorkspaceScriptModuleRequirementsTests.SetLocationAsync(session, elsewhere);
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !editorView.IsCompletionWindowOpen);
        Assert.Equal(prefix + suffix, document.Text);

        await WorkspaceScriptModuleRequirementsTests.SetLocationAsync(session, files.Root);
        document.Text = prefix[..^1] + suffix;
        editor.CaretOffset = prefix.Length - 1;
        window.KeyTextInput("r");
        await ExpectCompletionAsync();
        if (layout.StartsWith("nested-", StringComparison.Ordinal))
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, capture + "-completion.png", shell.ContentRoot)));
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => document.Text == prefix[..^3] + "'North Lab' # keep the comment" + footer);
        editor.CaretOffset = document.Text.IndexOf("North Lab", StringComparison.Ordinal) + 3;
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => window.GetVisualDescendants().OfType<CommandSignatureCard>().Any(card =>
            card.FindControl<TextBlock>("SignatureOrigin")?.Text == "Module file | SurveyTelemetry | Core/SurveyTelemetry.psm1" &&
            card.FindControl<TextBlock>("SignatureActiveParameter")?.Text == "-Station"));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, capture + "-signature.png", shell.ContentRoot)));

        editor.CaretOffset = document.Text.IndexOf(WorkspaceScriptModuleRequirementsTests.Command, StringComparison.Ordinal) + 4;
        Press(Key.F12, PhysicalKey.F12, RawInputModifiers.Alt);
        var offset = WorkspaceModuleRequirementsTests.ModuleSource.IndexOf(WorkspaceScriptModuleRequirementsTests.Command, StringComparison.Ordinal);
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.SourcePath == leaf &&
            UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor").CaretOffset == offset);
        Assert.False(vm.SelectedDocument!.IsDirty);
        Assert.DoesNotContain(vm.SelectedRunspace.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count != 0);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, capture + "-definition.png", shell.ContentRoot)));

        async Task OpenCompletionAsync()
        {
            Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await ExpectCompletionAsync();
        }

        async Task ExpectCompletionAsync()
        {
            await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen && editorView.VisibleCompletionItems.Contains("'North Lab'"));
            Assert.Equal(["'North Lab'"], editorView.VisibleCompletionItems);
        }

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }
}
