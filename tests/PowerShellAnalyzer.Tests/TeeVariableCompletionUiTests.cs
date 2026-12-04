using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class TeeVariableCompletionUiTests
{
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CtrlSpaceAndTabAcceptTheStoredFieldsWithoutRunningATee(bool inEditor)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1280;
        window.Height = 870;
        vm.AutoParse = false;
        var runspace = vm.SelectedRunspace!;
        const string field = "'Signal dB'";
        const string incomplete = "SigOld";
        var token = TestContext.Current.CancellationToken;

        if (inEditor)
        {
            var demoPath = Path.Combine(shell.ContentRoot, "scripts", "66zu-Tee-Variable-IntelliSense-Demo.ps1");
            await vm.OpenDocumentFromPathAsync(demoPath, token);
            var document = vm.SelectedDocument!;
            var demo = document.Text;
            var slot = demo.LastIndexOf(field, StringComparison.Ordinal);
            document.Text = demo.Remove(slot, field.Length).Insert(slot, incomplete);
            document.CaretOffset = slot + 3;
            var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
            Assert.True(editor.FocusEditor());
            Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen && editor.VisibleCompletionItems.Contains(field));
            var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
            Assert.Contains("Tee-Object capture", details.FindControl<TextBlock>("CandidateDetails")!.Text);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "tee-variable-intellisense.png", shell.ContentRoot)));
            Press(window, Key.Tab, PhysicalKey.Tab);
            await UiTestHost.WaitForAsync(() => document.Text == demo);
            Assert.False(document.IsDirty);
        }
        else
        {
            const string prefix = TeeVariableCompletionTests.Capture + " | Out-Null; $relayRows[1].Link.";
            const string suffix = " # keep the original draft suffix";
            var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
            var command = workspace.FindControl<TextBox>("CommandBox")!;
            var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
            command.Text = prefix + incomplete + suffix;
            command.CaretIndex = prefix.Length + 3;
            Assert.True(command.Focus());
            Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => popup.IsOpen);
            Assert.True(TeeVariableCompletionTests.IsTeeCapture(Assert.Single(runspace.CommandSuggestions).Item));
            Press(window, Key.Tab, PhysicalKey.Tab);
            await UiTestHost.WaitForAsync(() => !popup.IsOpen && command.Text == prefix + field + suffix);
        }

        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    private static void Press(MainWindow window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
