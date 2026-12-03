using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class SourceTypeDefinitionUiTests
{
    [AvaloniaFact]
    public async Task DefinitionHotkeyRevealsTheExactWorkspaceTypeAndInheritedMemberWithoutRunningTheSource()
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateDirectory(Path.Combine(TestPaths.FindRepoRoot(), "Agentworking", $"type-definitions-{Guid.NewGuid():N}"));
        try
        {
            var module = Path.Combine(folder.FullName, "HarborSurvey.Types.psm1");
            var script = Path.Combine(folder.FullName, "Inspect-Beacon.ps1");
            const string callerText = """
                using module './HarborSurvey.Types.psm1'

                # Inspect the class declaration, then follow the inherited property.
                [PsaNavigationRecord]::new(7).Station
                [PsaNavigationMode]::Verified
                """;
            await File.WriteAllTextAsync(module, SourceTypeDefinitionTests.Definitions, token);
            await File.WriteAllTextAsync(script, callerText, token);

            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var (window, owner) = (shell.Window, shell.ViewModel);
            window.Width = 1220;
            window.Height = 885;
            owner.AutoParse = false;
            await owner.OpenFolderAsync(folder.FullName, token);
            await owner.OpenDocumentFromPathAsync(script, token);
            var caller = owner.SelectedDocument!;
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
            var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
            await UiTestHost.WaitForAsync(() => editor.Text == callerText);
            Assert.True(view.FocusEditor());
            var typeUse = callerText.IndexOf("PsaNavigationRecord", StringComparison.Ordinal) + 4;
            editor.CaretOffset = typeUse;
            PressDefinition(window);
            var declarations = SourceTypeDefinitionTests.Definitions;
            var typeOffset = declarations.IndexOf("class PsaNavigationRecord", StringComparison.Ordinal) + "class ".Length;
            await UiTestHost.WaitForAsync(() => owner.SelectedDocument?.SourcePath == module &&
                editor.CaretOffset == typeOffset && editor.TextArea.IsFocused);
            var target = owner.SelectedDocument!;
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-type-definition.png", shell.ContentRoot)));
            Assert.True(owner.NavigateSourceBackCommand.CanExecute(null));
            owner.NavigateSourceBackCommand.Execute(null);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(owner.SelectedDocument, caller) && editor.CaretOffset == typeUse);

            target.Text = "# Unsaved description\n" + target.Text;
            editor.CaretOffset = callerText.IndexOf(".Station", StringComparison.Ordinal) + 3;
            PressDefinition(window);
            var memberOffset = target.Text.IndexOf("$Station", StringComparison.Ordinal);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(owner.SelectedDocument, target) &&
                editor.CaretOffset == memberOffset && editor.TextArea.IsFocused);
            Assert.Contains("PsaNavigationBase.Station", owner.StatusText, StringComparison.Ordinal);
            Assert.True(target.IsDirty);
            Assert.Equal(declarations, await File.ReadAllTextAsync(module, token));
            Assert.DoesNotContain(owner.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
        }
        finally { folder.Delete(recursive: true); }
    }

    private static void PressDefinition(MainWindow window)
    {
        window.KeyPress(Key.F12, RawInputModifiers.Alt, PhysicalKey.F12, null);
        window.KeyRelease(Key.F12, RawInputModifiers.Alt, PhysicalKey.F12, null);
    }
}
