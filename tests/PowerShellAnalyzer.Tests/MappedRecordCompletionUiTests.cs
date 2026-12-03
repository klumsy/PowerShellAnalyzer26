using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class MappedRecordCompletionUiTests
{
    [AvaloniaFact]
    public async Task EditorCompletesANestedFieldInTheMappedLiteralPipeline()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = 1240;
        window.Height = 850;
        owner.AutoParse = false;
        var doc = owner.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        const string prefix = """
            #region @1 Coastal relay telemetry
            $mapped = @(
                [pscustomobject]@{ Relay = 'Beacon'; Link = @{ 'Signal Strength' = -38 } }
                [pscustomobject]@{ Relay = 'Alder'; Link = @{ 'Signal Strength' = -42 } }
            ) | ForEach-Object {
                [pscustomobject]@{
                    Relay = $_.Relay
                    Telemetry = [pscustomobject]@{ Radio = $_.Link; Unit = 'dBm' }
                }
            }
            $mapped[0].Telemetry.Radio.
            """;
        const string suffix = " # Preserve this comment\n#endregion";
        doc.Text = prefix + "SigOld" + suffix;
        doc.CaretOffset = prefix.Length + 3;
        Assert.True(editor.FocusEditor());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen && editor.VisibleCompletionItems.Contains("'Signal Strength'"));
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Contains("Mapped record output", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "mapped-record-intellisense.png", shell.ContentRoot)));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => doc.Text == prefix + "'Signal Strength'" + suffix);
        Assert.DoesNotContain(owner.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task ReplCompletesTheMappedJsonRecordWithoutRunning()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        const string prefix = """
            ('{"Link":{"Signal Strength":-38}}' | ConvertFrom-Json | % { [pscustomobject]@{ Telemetry = $_.Link } }).Telemetry.
            """;
        const string suffix = " # keep this draft";
        command.Text = prefix + "SigOld" + suffix;
        command.CaretIndex = prefix.Length + 3;
        Assert.True(command.Focus());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.True(MappedRecordCompletionTests.IsMapped(Assert.Single(runspace.CommandSuggestions).Item));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !popup.IsOpen && command.Text == prefix + "'Signal Strength'" + suffix);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    private static void Press(MainWindow window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
