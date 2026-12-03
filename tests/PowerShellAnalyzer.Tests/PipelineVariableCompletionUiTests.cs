using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class PipelineVariableCompletionUiTests
{
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AcceptsEarlierStageFieldWithoutSubmittingTheCommand(bool inEditor)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1320;
        window.Height = 830;
        vm.AutoParse = false;
        var runspace = vm.SelectedRunspace!;
        const string member = "SigOld";
        const string insertion = "'Signal dB'";
        string actual;
        string expected;

        if (inEditor)
        {
            const string prefix = """
                #region @1 Harbor relay health
                '{"Station":"North Beacon","Link":{"Signal dB":-38}}' |
                    ConvertFrom-Json -PipelineVariable station |
                    Select-Object Station |
                    ForEach-Object {
                        [pscustomobject]@{
                            Station  = $_.Station
                            SignalDb = $station.Link.
                """;
            const string suffix = """
                 # Original capture, not the projected row
                        }
                    }
                #endregion
                """;
            var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
            var doc = vm.SelectedDocument!;
            doc.Text = prefix + member + suffix;
            doc.CaretOffset = prefix.Length + 3;
            Assert.True(editor.FocusEditor());
            Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen && editor.VisibleCompletionItems.Contains(insertion));
            var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
            Assert.Contains("Pipeline variable output", details.FindControl<TextBlock>("CandidateDetails")!.Text);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "pipeline-variable-intellisense.png", shell.ContentRoot)));
            Press(window, Key.Tab, PhysicalKey.Tab);
            expected = prefix + insertion + suffix;
            await UiTestHost.WaitForAsync(() => doc.Text == expected);
            actual = doc.Text;
        }
        else
        {
            var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
            var command = workspace.FindControl<TextBox>("CommandBox")!;
            var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
            const string prefix = PipelineVariableCompletionTests.MappedPipeline;
            const string suffix = " } } # keep";
            command.Text = prefix + member + suffix;
            command.CaretIndex = prefix.Length + 3;
            Assert.True(command.Focus());
            Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => popup.IsOpen);
            Assert.True(PipelineVariableCompletionTests.IsPipelineVariable(Assert.Single(runspace.CommandSuggestions).Item));
            Press(window, Key.Tab, PhysicalKey.Tab);
            expected = prefix + insertion + suffix;
            await UiTestHost.WaitForAsync(() => !popup.IsOpen && command.Text == expected);
            actual = command.Text!;
        }

        Assert.Equal(expected, actual);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    private static void Press(MainWindow window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
