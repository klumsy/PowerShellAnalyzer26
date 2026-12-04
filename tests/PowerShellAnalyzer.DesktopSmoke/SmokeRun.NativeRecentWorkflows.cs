using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyNativeRecentAuthoringAsync(MainWindow window, MainWindowViewModel owner, RunspaceTabViewModel runspace,
        string backend, Func<Window, Task> waitForInput, Func<Window, Key, KeyModifiers, Task> send)
    {
        var execution = runspace.ExecutionRevision;
        var history = runspace.ResultHistory;
        var folder = Directory.CreateDirectory(Path.Combine(scratch, "Recent editor workflows")).FullName;
        await owner.OpenFolderAsync(folder);

        Stage("Complete the exact selected row's nested key before running the draft");
        var (sample, view, editor) = await OpenAsync("67d-Selected-Row-IntelliSense-Demo.ps1");
        var original = editor.Text;
        var start = original.IndexOf(".Packet.'Signal dB'", StringComparison.Ordinal) + ".Packet.".Length;
        sample.Text = original.Remove(start, "'Signal dB'".Length).Insert(start, "SigOld");
        await WaitUntilAsync(() => editor.Text == sample.Text);
        editor.CaretOffset = start + 3;
        await waitForInput(window);
        await send(window, Key.Space, KeyModifiers.Control);
        await WaitUntilAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems.Contains("'Signal dB'"));
        var candidate = window.GetVisualDescendants().OfType<CompletionCandidateDetails>().Single();
        Require(FindByName<TextBlock>(candidate, "CandidateDetails").Text?.Contains("Selected row output", StringComparison.Ordinal) == true,
            "The nested field did not come from the selected draft row.");
        await CaptureAsync(window, $"{backend}-selected-row-completion.png");
        await send(window, Key.Tab, KeyModifiers.None);
        await WaitUntilAsync(() => sample.Text == original && !view.IsCompletionWindowOpen);
        Require(editor.CaretOffset == start + "'Signal dB'".Length && await File.ReadAllTextAsync(sample.SourcePath!) == original,
            "Accepting the field moved the caret or changed the wrong source span.");
        _report["NativeSelectedRowCompletion"] = new { Key = "Signal dB", ExactSpan = true, NoExecutionOrSave = true };

        Stage("Open draft function help on its parameter alias and copy an example into a draft using the keyboard");
        var (source, _, helpEditor) = await OpenAsync("63-Draft-Function-Help-Demo.ps1");
        var saved = source.Text;
        source.Text = saved.Replace("Summarizes an observation", "Summarizes a draft observation", StringComparison.Ordinal);
        await WaitUntilAsync(() => helpEditor.Text == source.Text);
        helpEditor.CaretOffset = helpEditor.Text.LastIndexOf("-Area", StringComparison.Ordinal) + 2;
        await waitForInput(window);
        await send(window, Key.F1, KeyModifiers.None);
        var workspace = FindByName<RunspaceWorkspaceView>(window, "RunspaceWorkspace");
        var scroll = workspace.FindControl<ScrollViewer>("HelpArticleScrollViewer")!;
        var article = workspace.FindControl<StackPanel>("HelpArticleBody")!;
        var items = workspace.FindControl<ItemsControl>("HelpParameterItems")!;
        await WaitUntilAsync(() => runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.Help &&
            runspace.HelpContent is { SourceHelpFile: "63-Draft-Function-Help-Demo.ps1" } &&
            scroll.Offset.Y > 0 && items.GetRealizedContainers().Any(card => card.DataContext is HelpParameter { Name: "Region" } &&
                card.TranslatePoint(default, article) is { } location &&
                Math.Abs(scroll.Offset.Y - Math.Clamp(location.Y - 4, 0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height))) <= 1));
        Require(runspace.HelpContent!.Synopsis.Contains("draft observation", StringComparison.Ordinal), "F1 read the saved source instead of the draft.");
        var examples = workspace.FindControl<StackPanel>("HelpExamplesSection")!;
        var example = runspace.HelpContent.Examples[0];
        Require(example.Code == "Get-RelaySummary -Region West", "The authored example includes its prompt or prose.");
        Button? openExample = null;
        await WaitUntilAsync(() => (openExample = examples.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
            ReferenceEquals(button.DataContext, example) && AutomationProperties.GetName(button) == "Open PowerShell example as a draft")) is not null);
        openExample!.BringIntoView();
        Require(openExample.Focus(), "Could not focus the help example action.");
        await waitForInput(window);
        await CaptureAsync(window, $"{backend}-draft-help-examples.png");
        await send(window, Key.Enter, KeyModifiers.None);
        await WaitUntilAsync(() => owner.SelectedDocument is { SourcePath: null, Text: "Get-RelaySummary -Region West" });
        Require(source.IsDirty && await File.ReadAllTextAsync(source.SourcePath!) == saved && runspace.ExecutionRevision == execution &&
            ReferenceEquals(runspace.ResultHistory, history), "Help saved or executed the original draft or its example.");
        _report["NativeDraftHelp"] = new { Source = source.Title, Parameter = "Region", ViaAlias = "Area", Example = example.Code,
            UnsavedSource = true, NoExecutionOrSave = true };

        async Task<(DocumentTabViewModel Draft, DocumentEditorView View, TextEditor Editor)> OpenAsync(string name)
        {
            var target = Path.Combine(folder, name);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", name), target);
            await owner.OpenDocumentFromPathAsync(target);
            var draft = owner.SelectedDocument!;
            DocumentEditorView? pane = null;
            await WaitUntilAsync(() => (pane = window.GetVisualDescendants().OfType<DocumentEditorView>()
                .FirstOrDefault(control => control.IsEffectivelyVisible && ReferenceEquals(control.DataContext, draft))) is not null);
            Require(pane!.FocusEditor(), $"Could not focus {name}.");
            return (draft, pane, FindByName<TextEditor>(pane, "Editor"));
        }
    }

    private async Task VerifyNativeKeptResultsFilterAsync(MainWindow window, RunspaceTabViewModel runspace,
        Func<string, int, Task> submit, string backend, Func<Window, Task> waitForInput,
        Func<Window, Key, KeyModifiers, Task> send, Func<Window, string, Task> type)
    {
        Stage("Keep a grouped Results filter with native input, then clear it after an empty run");
        await submit("'North Harbor'; 'Cliff'", 2);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.SelectedResultExplorerMode = ResultExplorerMode.Grouped;
        var workspace = FindByName<RunspaceWorkspaceView>(window, "RunspaceWorkspace");
        var button = FindByName<Button>(workspace, "ResultFilterButton");
        var flyout = (Flyout)button.Flyout!;
        var input = workspace.FindControl<TextBox>("ResultFilterInput")!;
        var keep = workspace.FindControl<CheckBox>("ResultFilterKeep")!;
        await WaitUntilAsync(() => runspace.VisibleResultRows.Count == 2 && !runspace.IsGroupedResultsUpdating);
        await OpenAsync();
        await type(window, "Harbor");
        await WaitUntilAsync(() => input.Text == "Harbor");
        await send(window, Key.Tab, KeyModifiers.None);
        await WaitUntilAsync(() => keep.IsFocused);
        await send(window, Key.Space, KeyModifiers.None);
        await WaitUntilAsync(() => keep.IsChecked == true);
        await send(window, Key.Tab, KeyModifiers.Shift);
        await WaitUntilAsync(() => input.IsFocused);
        await send(window, Key.Enter, KeyModifiers.None);
        await WaitUntilAsync(() => !flyout.IsOpen && runspace.KeepGroupedResultFilter && runspace.VisibleResultRows.Count == 1);
        var previous = runspace.ResultHistory;
        await submit("'Cliff'; 'Outer Harbor'; 'Ridge'", 3);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        await WaitUntilAsync(() => !runspace.IsGroupedResultsUpdating && runspace.VisibleResultRows is [var row] &&
            row.OutputIndex == 1 && row.Cells.Values.Contains("Outer Harbor"));
        Require(!ReferenceEquals(runspace.ResultHistory, previous) && runspace.HierarchicalResultRoots.Count == 3 &&
            runspace.GroupedResultSummaryText.Contains("Filter kept.", StringComparison.Ordinal), "Rerunning reused an old row or hid underlying output.");
        await OpenAsync();
        await CaptureAsync(window, $"{backend}-kept-results-filter.png");
        await send(window, Key.Escape, KeyModifiers.None);
        await WaitUntilAsync(() => !flyout.IsOpen);
        await submit("if ($false) { 'No output' }", 0);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        await OpenAsync();
        Require(workspace.FindControl<Button>("ResultFilterClear")!.Focus(), "Could not focus Clear filter with no rows.");
        await send(window, Key.Enter, KeyModifiers.None);
        await WaitUntilAsync(() => !flyout.IsOpen && !runspace.HasGroupedResultFilter && !runspace.KeepGroupedResultFilter);
        _report["NativeKeptResultsFilter"] = new { Query = "Harbor", NewMatch = "Outer Harbor", CapturedRows = 3,
            NewCapture = true, ClearedAfterEmptyRun = true };

        async Task OpenAsync()
        {
            await WaitUntilAsync(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
            await waitForInput(window);
            Require(button.Focus(), "Could not focus the grouped Results filter.");
            await send(window, Key.Enter, KeyModifiers.None);
            await WaitUntilAsync(() => flyout.IsOpen && input.IsFocused);
            await waitForInput(window);
        }
    }
}
