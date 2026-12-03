using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class OutVariableCompletionUiTests
{
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TabAcceptsASavedFieldWithoutRunningTheEarlierStatement(bool inEditor)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1300;
        window.Height = 840;
        vm.AutoParse = false;
        var runspace = vm.SelectedRunspace!;
        const string member = "SigOld";
        const string insertion = "'Signal dB'";

        if (inEditor)
        {
            const string prefix = """
                #region @1 Harbor survey
                '[
                    {"Station":"North Beacon","Link":{"Signal dB":-38}},
                    {"Station":"Pilot Pier","Link":{"Signal dB":-62}}
                ]' |
                    ConvertFrom-Json -OutVariable stations |
                    Select-Object Station |
                    Out-Null

                $stations[1].Link.
                """;
            const string suffix = " # Read the original Pilot Pier record\n#endregion";
            var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
            var doc = vm.SelectedDocument!;
            doc.Text = prefix + member + suffix;
            doc.CaretOffset = prefix.Length + 3;
            Assert.True(editor.FocusEditor());
            Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen && editor.VisibleCompletionItems.Contains(insertion));
            var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
            Assert.Contains("OutVariable rows", details.FindControl<TextBlock>("CandidateDetails")!.Text);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "out-variable-intellisense.png", shell.ContentRoot)));
            Press(window, Key.Tab, PhysicalKey.Tab);
            await UiTestHost.WaitForAsync(() => doc.Text == prefix + insertion + suffix);
        }
        else
        {
            const string prefix = OutVariableCompletionTests.Capture + "; $stations[1].Link.";
            const string suffix = " # keep this note";
            var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
            var command = workspace.FindControl<TextBox>("CommandBox")!;
            var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
            command.Text = prefix + member + suffix;
            command.CaretIndex = prefix.Length + 3;
            Assert.True(command.Focus());
            Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => popup.IsOpen);
            Assert.True(OutVariableCompletionTests.IsCaptured(Assert.Single(runspace.CommandSuggestions).Item));
            Press(window, Key.Tab, PhysicalKey.Tab);
            await UiTestHost.WaitForAsync(() => !popup.IsOpen && command.Text == prefix + insertion + suffix);
        }
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    private static void Press(MainWindow window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
