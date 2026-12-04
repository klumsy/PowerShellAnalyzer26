using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ForEachProjectionCompletionUiTests
{
    [AvaloniaFact]
    public async Task ParallelWorkerAndDownstreamProjectionCompleteWithoutSubmittingEitherDraft()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        owner.AutoParse = false;
        var doc = owner.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        const string prefix = """
            #region @1 Parallel survey workers
            @'
            [
              { "Packet": { "Relay Station": "Alder", "SignalDb": -42 } },
              { "Packet": { "Relay Station": "Pier", "SignalDb": -53 } }
            ]
            '@ | ConvertFrom-Json | ForEach-Object -ThrottleLimit 2 -Parallel {
                $station = $PSItem.Packet.
            """;
        const string suffix = "\n    [pscustomobject]@{ Station = $station; SignalDb = $_.Packet.SignalDb }\n}\n#endregion";
        doc.Text = prefix + "RelOld" + suffix;
        doc.CaretOffset = prefix.Length + 3;
        Assert.True(editor.FocusEditor());

        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen && editor.VisibleCompletionItems.Contains("'Relay Station'"));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "parallel-worker-intellisense.png", shell.ContentRoot)));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => doc.Text == prefix + "'Relay Station'" + suffix);

        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        var runspace = owner.SelectedRunspace!;
        const string commandPrefix = ForEachProjectionCompletionTests.Json + " | % -Parallel { $_.Packet } | Sort-Object -Property ";
        command.Text = commandPrefix + "SigOld -Descending # keep the tail";
        command.CaretIndex = commandPrefix.Length + 3;
        Assert.True(command.Focus());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen && runspace.CommandSuggestions.Any(row =>
            ForEachProjectionCompletionTests.IsExpanded(row.Item) && row.Item.CompletionText == "SignalDb"));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !popup.IsOpen && command.Text == commandPrefix + "SignalDb -Descending # keep the tail");
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task EditorAndCommandBarCompleteExpandedFieldsWithoutExecutingEitherDraft()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = 1220;
        window.Height = 830;
        owner.AutoParse = false;
        var doc = owner.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        const string prefix = """
            #region @1 Inspect survey packets
            $packets = @'
            [
              { "Packet": { "Relay Station": "Alder", "SignalDb": -42 } },
              { "Packet": { "Relay Station": "Pier", "SignalDb": -53 } }
            ]
            '@ | ConvertFrom-Json |
                ForEach-Object { $_.Packet }

            foreach ($packet in $packets) {
                $packet.
            """;
        const string suffix = " # An original field on the expanded record\n}\n#endregion";
        doc.Text = prefix + "RelOld" + suffix;
        doc.CaretOffset = prefix.Length + 3;
        Assert.True(editor.FocusEditor());

        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen && editor.VisibleCompletionItems.Contains("'Relay Station'"));
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Contains("Expanded record output", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "foreach-projection-intellisense.png", shell.ContentRoot)));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => doc.Text == prefix + "'Relay Station'" + suffix);

        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        var runspace = owner.SelectedRunspace!;
        const string commandPrefix = ForEachProjectionCompletionTests.Json + " | % -MemberName Packet | Sort-Object -Property ";
        command.Text = commandPrefix + "SigOld -Descending # preserve";
        command.CaretIndex = commandPrefix.Length + 3;
        Assert.True(command.Focus());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen && runspace.CommandSuggestions.Any(row =>
            ForEachProjectionCompletionTests.IsExpanded(row.Item) && row.Item.CompletionText == "SignalDb"));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !popup.IsOpen && command.Text == commandPrefix + "SignalDb -Descending # preserve");
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    private static void Press(MainWindow window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
