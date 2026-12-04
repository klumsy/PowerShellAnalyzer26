using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyNativeAuthoringAndHierarchyAsync(MainWindow window, MainWindowViewModel owner, RunspaceTabViewModel runspace,
        Func<string, int, Task> submit, Func<Key, KeyModifiers, Task> send, string backend)
    {
        Stage("Complete and navigate a dot-sourced helper through literal caller setup");
        window.Width = 980;
        window.Height = 710;
        var workspace = Path.Combine(AppContext.BaseDirectory, "Fixtures", "RelayHelper");
        var path = Path.Combine(workspace, "Relay.ps1");
        var helper = Path.Combine(workspace, "RelayHelperDemo", "RelayCheckpoint.ps1");
        var original = await File.ReadAllTextAsync(path);
        var proof = runspace.LatestExecutionRequestId;
        owner.AutoParse = false;
        await owner.OpenFolderAsync(workspace);
        await owner.OpenDocumentFromPathAsync(path);
        var draft = owner.SelectedDocument!;
        var view = await EditorAsync(draft);
        var editor = FindByName<TextEditor>(view, "Editor");
        const string choice = "North Pier";
        const string command = "Get-DemoRelayCheckpoint";
        draft.Text = original.Replace(choice, "NorthTypo", StringComparison.Ordinal);
        await WaitUntilAsync(() => editor.Text == draft.Text);
        editor.CaretOffset = draft.Text.IndexOf("NorthTypo", StringComparison.Ordinal) + "North".Length;
        Require(view.FocusEditor(), "Could not focus the dot-sourced helper caller.");
        await send(Key.Space, KeyModifiers.Control);
        await WaitUntilAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems.Contains("'North Pier'"),
            () => $"Helper completion was not offered: {string.Join(", ", view.VisibleCompletionItems)}.");
        await send(Key.Tab, KeyModifiers.None);
        await WaitUntilAsync(() => draft.Text == original && !view.IsCompletionWindowOpen);
        editor.CaretOffset = original.IndexOf(choice, StringComparison.Ordinal) + 3;
        await send(Key.Space, KeyModifiers.Control | KeyModifiers.Shift);
        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<CommandSignatureCard>().Any(card =>
            card.FindControl<TextBlock>("SignatureOrigin")?.Text?.Replace('\\', '/') == "Dot-sourced file | RelayHelperDemo/RelayCheckpoint.ps1" &&
            card.FindControl<TextBlock>("SignatureActiveParameter")?.Text == "-Station"));
        await CaptureAsync(window, $"{backend}-helper-literal-setup.png");
        editor.CaretOffset = original.IndexOf(command, StringComparison.Ordinal) + 3;
        await send(Key.F12, KeyModifiers.Alt);
        await WaitUntilAsync(() => owner.SelectedDocument?.SourcePath == helper);
        var helperEditor = FindByName<TextEditor>(await EditorAsync(owner.SelectedDocument!), "Editor");
        await WaitUntilAsync(() => helperEditor.CaretOffset == helperEditor.Text.IndexOf(command, StringComparison.Ordinal));
        Require(await File.ReadAllTextAsync(path) == original && runspace.LatestExecutionRequestId == proof,
            "Completion or navigation wrote the caller or ran a pipeline.");
        _report["LiteralSetupHelper"] = new { Completion = choice, Parameter = "-Station", Source = "RelayCheckpoint.ps1", PipelineUnchanged = true };

        Stage("Switch editor tabs and return to a retained selection and viewport");
        owner.NewDocumentCommand.Execute(null);
        var longDraft = owner.SelectedDocument!;
        longDraft.Text = string.Join('\n', Enumerable.Range(1, 130).Select(index =>
            $"$reading = [pscustomobject]@{{ Station = 'Harbor'; Sample = {index}; Signal = -43 }} # fixture"));
        var longView = await EditorAsync(longDraft);
        var longEditor = FindByName<TextEditor>(longView, "Editor");
        await WaitUntilAsync(() => longEditor.TextArea.TextView.VisualLinesValid && longEditor.Document.LineCount == 130);
        var line = longEditor.Document.GetLineByNumber(62);
        var anchor = line.Offset + 8;
        var active = line.Offset + 1;
        longEditor.CaretOffset = active;
        longEditor.TextArea.Selection = Selection.Create(longEditor.TextArea, anchor, active);
        longEditor.ScrollToLine(60);
        await WaitUntilAsync(() => longEditor.TextArea.TextView.VerticalOffset > 0 && longEditor.TextArea.TextView.VisualLinesValid);
        var offset = longEditor.TextArea.TextView.ScrollOffset;
        owner.NewDocumentCommand.Execute(null);
        var shortDraft = owner.SelectedDocument!;
        shortDraft.Text = "$brief = 'Elsewhere'";
        Require((await EditorAsync(shortDraft)).FocusEditor(), "Could not focus the intervening tab.");
        await send(Key.Tab, KeyModifiers.Control);
        await WaitUntilAsync(() => ReferenceEquals(owner.SelectedDocument, longDraft));
        var restored = FindByName<TextEditor>(await EditorAsync(longDraft), "Editor");
        await WaitUntilAsync(() => restored.TextArea.TextView.ScrollOffset == offset && restored.TextArea.TextView.VisualLinesValid);
        Require(restored.CaretOffset == active && restored.SelectionLength == 7 &&
            restored.Document.GetOffset(restored.TextArea.Selection.StartPosition.Location) == anchor &&
            restored.Document.GetOffset(restored.TextArea.Selection.EndPosition.Location) == active,
            "Tab switching did not restore the exact backwards selection.");
        _report["TabViewRestore"] = new { Line = 62, BackwardSelection = true, ViewportRestored = true };

        Stage("Fold hierarchy to the output list and restore the exact captured branch");
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.IsHierarchicalResultsMode = true;
        await submit("""
            'Harbor', 'Ridge', 'Valley' | ForEach-Object {
                [pscustomobject]@{ Station = $_; Report = [ordered]@{ State = 'Online'; Samples = @(12, 15, 17) } }
            }
            """, 3);
        var grid = FindByName<TreeDataGrid>(window, "HierarchicalResultsTreeGrid");
        var source = runspace.HierarchicalResultsTreeSource!;
        await WaitUntilAsync(() => grid.IsEffectivelyVisible && ReferenceEquals(grid.Source, source) &&
            grid.RowsPresenter is not null && source.Rows.Count == 3 && runspace.HierarchicalResultRoots.Count == 3);
        var root = new IndexPath(1);
        var report = await OpenChildAsync(root, "Report");
        var state = await OpenChildAsync(report, "State");
        var untouched = runspace.HierarchicalResultRoots[2];
        var selection = source.RowSelection!;
        selection.SelectedIndex = state;
        var captured = selection.SelectedItem;
        var history = runspace.ResultHistory;
        var cell = await CellAsync(state);
        Require(cell.Focus(), "Could not focus the selected nested record.");
        await send(Key.G, KeyModifiers.Control | KeyModifiers.Shift);
        await WaitUntilAsync(() => source.Rows.Count == 3 && selection.SelectedIndex == root);
        await WaitUntilAsync(() => grid.TryGetRow(1)?.IsKeyboardFocusWithin == true);
        await CaptureAsync(window, $"{backend}-hierarchy-overview.png");
        await send(Key.G, KeyModifiers.Control | KeyModifiers.Shift);
        await WaitUntilAsync(() => selection.SelectedIndex == state && ReferenceEquals(selection.SelectedItem, captured) &&
            grid.TryGetRow(source.Rows.ModelIndexToRowIndex(state))?.IsKeyboardFocusWithin == true);
        Require(untouched.Children is [{ IsPlaceholder: true }] && ReferenceEquals(history, runspace.ResultHistory) &&
            captured?.Contents == "Online", "Restoring the branch loaded unrelated data or changed the capture.");
        await CaptureAsync(window, $"{backend}-hierarchy-restored.png");
        _report["HierarchyOverview"] = new { Roots = 3, RestoredPath = "Output [1] / Report / State", Value = "Online",
            FocusRestored = true, UnopenedBranchStillUnloaded = true };

        async Task<DocumentEditorView> EditorAsync(DocumentTabViewModel document)
        {
            await WaitUntilAsync(() => Editors().Any());
            return Editors().Single();
            IEnumerable<DocumentEditorView> Editors() => window.GetVisualDescendants().OfType<DocumentEditorView>().Where(view =>
                view.IsEffectivelyVisible && ReferenceEquals(view.DataContext, document));
        }

        async Task<IndexPath> OpenChildAsync(IndexPath parentPath, string name)
        {
            Require(source.TryGetModelAt(parentPath, out var parent) && parent is not null,
                $"Hierarchy parent {parentPath} is missing ({source.Rows.Count} visible rows).");
            source.Expand(parentPath);
            await WaitUntilAsync(() => parent!.Children.Any(node => node.Name == name && !node.IsPlaceholder));
            return parentPath.Append(parent!.Children.IndexOf(parent.Children.Single(node => node.Name == name)));
        }

        async Task<Control> CellAsync(IndexPath modelPath)
        {
            var rowIndex = source.Rows.ModelIndexToRowIndex(modelPath);
            Require(rowIndex >= 0, "Hierarchy row is not visible.");
            grid.RowsPresenter!.BringIntoView(rowIndex);
            await WaitUntilAsync(() => grid.TryGetRow(rowIndex)?.TryGetCell(0) is { Bounds.Height: > 0 });
            return grid.TryGetRow(rowIndex)!.TryGetCell(0)!;
        }
    }
}
