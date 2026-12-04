using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class CollectionRecordCompletionUiTests
{
    [AvaloniaFact]
    public async Task FilteredRowsCompleteThroughTabInTheEditorAndReplWithoutExecution()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = 1160;
        window.Height = 800;
        owner.AutoParse = false;
        var doc = owner.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var path = Path.Combine(shell.ContentRoot, "scripts", "67f-Filtered-Record-IntelliSense-Demo.ps1");
        var source = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        const string candidate = "'Signal dB'";
        var offset = source.LastIndexOf(candidate, StringComparison.Ordinal);
        doc.Text = source.Remove(offset, candidate.Length).Insert(offset, "SigOld");
        doc.CaretOffset = offset + 3;
        Assert.True(editor.FocusEditor());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen && editor.VisibleCompletionItems.Contains(candidate));
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Contains("Filtered record output", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "filtered-record-intellisense.png", shell.ContentRoot)));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => doc.Text == source);

        var command = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!.FindControl<TextBox>("CommandBox")!;
        var runspace = owner.SelectedRunspace!;
        var before = FilteredRecordCompletionTests.Source + "($readings | Where-Object Kind -ceq 'Link').Packet.";
        const string after = " # preserve this comment";
        command.Text = before + "SigOld" + after;
        command.CaretIndex = before.Length + 3;
        Assert.True(command.Focus());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => runspace.CommandSuggestions.Any(row =>
            FilteredRecordCompletionTests.IsFiltered(row.Item) && row.Item.CompletionText == candidate));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => command.Text == before + candidate + after);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task RankedRowCompletionReplacesTheExactNestedFieldInEditorAndCommandBar()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = 1200;
        window.Height = 790;
        owner.AutoParse = false;
        var doc = owner.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var path = Path.Combine(shell.ContentRoot, "scripts", "67e-Ranked-Record-IntelliSense-Demo.ps1");
        var source = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        const string candidate = "'Signal dB'";
        const string prefix = "$strongest[0].Antenna.";
        var fieldOffset = source.IndexOf(prefix + candidate, StringComparison.Ordinal) + prefix.Length;
        doc.Text = source.Remove(fieldOffset, candidate.Length).Insert(fieldOffset, "SigOld");
        doc.CaretOffset = fieldOffset + 3;
        Assert.True(editor.FocusEditor());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen && editor.VisibleCompletionItems.Contains(candidate));
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Contains("Ranked record output", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "ranked-record-intellisense.png", shell.ContentRoot)));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => doc.Text == source);

        var command = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!.FindControl<TextBox>("CommandBox")!;
        var runspace = owner.SelectedRunspace!;
        var commandPrefix = RankedRecordCompletionTests.Source + "($readings | Sort-Object Rank -Descending -Top 1).Payload.";
        const string comment = " # keep this suffix";
        command.Text = commandPrefix + "SigOld" + comment;
        command.CaretIndex = commandPrefix.Length + 3;
        Assert.True(command.Focus());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => runspace.CommandSuggestions.Any(row =>
            RankedRecordCompletionTests.IsRanked(row.Item) && row.Item.CompletionText == candidate));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => command.Text == commandPrefix + candidate + comment);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task SelectedRowDemoOffersTheExactNestedFieldBeforeRunningTheScript()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = 1280;
        window.Height = 840;
        owner.AutoParse = false;
        var doc = owner.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var path = Path.Combine(shell.ContentRoot, "scripts", "67d-Selected-Row-IntelliSense-Demo.ps1");
        var original = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        var offset = original.IndexOf(".Packet.'Signal dB'", StringComparison.Ordinal) + ".Packet.".Length;
        doc.Text = original.Remove(offset, "'Signal dB'".Length).Insert(offset, "SigOld");
        doc.CaretOffset = offset + 3;
        Assert.True(editor.FocusEditor());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen && editor.VisibleCompletionItems.Contains("'Signal dB'"));
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Contains("Selected row output", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "selected-row-intellisense.png", shell.ContentRoot)));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => doc.Text == original);
        Assert.DoesNotContain(owner.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task TheShippedLiteralRecordDemoCompletesBeforeAnyPipelineRuns()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var owner = shell.ViewModel;
        owner.AutoParse = false;
        var doc = owner.SelectedDocument!;
        var token = TestContext.Current.CancellationToken;
        var script = Path.Combine(shell.ContentRoot, "scripts", "67a-Stored-Record-Pipeline-IntelliSense-Demo.ps1");
        var original = await File.ReadAllTextAsync(script, token);
        var prefix = original[..original.LastIndexOf("'Signal dB'", StringComparison.Ordinal)];
        var suffix = original[(prefix.Length + "'Signal dB'".Length)..];
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        doc.Text = prefix + "SigOld" + suffix;
        doc.CaretOffset = prefix.Length + 3;
        Assert.True(view.FocusEditor());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems.Contains("'Signal dB'"));
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Contains("literal draft records", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "stored-record-pipeline-intellisense.png", shell.ContentRoot)));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => doc.Text == original);

        var command = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!.FindControl<TextBox>("CommandBox")!;
        var runspace = owner.SelectedRunspace!;
        var pipeline = StoredLiteralRecordCompletionTests.Source + "$stations | Select-Object -Property ";
        command.Text = pipeline + "StaOld # keep this suffix";
        command.CaretIndex = pipeline.Length + 3;
        Assert.True(command.Focus());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => runspace.CommandSuggestions.Any(row => StoredLiteralRecordCompletionTests.IsStoredRecord(row.Item) &&
            row.Item.CompletionText == "Station"));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => command.Text == pipeline + "Station # keep this suffix");
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task BothSurfacesAcceptACollectionFieldWithoutRunningTheCallback()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = 1220;
        window.Height = 830;
        owner.AutoParse = false;
        var doc = owner.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        const string prefix = """
            #region @1 Find the first relay with a ready link
            $readings = @(
                [pscustomobject]@{ Station = 'Alder'; 'Link State' = 'Ready'; Signal = 42 }
                [pscustomobject]@{ Station = 'Pier'; 'Link State' = 'Hold'; Signal = 53 }
            )

            $readings.PSWhere({ $_.
            """;
        const string suffix = " -eq 'Ready' }, 'First') # Preserve the rest of the call\n#endregion";
        doc.Text = prefix + "LinOld" + suffix;
        doc.CaretOffset = prefix.Length + 3;
        Assert.True(editor.FocusEditor());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen && editor.VisibleCompletionItems.Contains("'Link State'"));
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Contains("Collection record", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "collection-method-intellisense.png", shell.ContentRoot)));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => doc.Text == prefix + "'Link State'" + suffix);

        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        var runspace = owner.SelectedRunspace!;
        const string commandPrefix = """
            @('[{"Packet":{"Relay Station":"Alder"}}]' | ConvertFrom-Json).PSForEach({ $_.Packet })[0].
            """;
        command.Text = commandPrefix + "RelOld # Preserve this suffix";
        command.CaretIndex = commandPrefix.Length + 3;
        Assert.True(command.Focus());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen && runspace.CommandSuggestions.Any(row =>
            CollectionRecordCompletionTests.IsCollection(row.Item) && row.Item.CompletionText == "'Relay Station'"));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !popup.IsOpen && command.Text == commandPrefix + "'Relay Station' # Preserve this suffix");
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    private static void Press(MainWindow window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
