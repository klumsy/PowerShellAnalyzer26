using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyNativeAssignedSurveyAndInspectorAsync(MainWindow window, MainWindowViewModel owner,
        RunspaceTabViewModel runspace, Func<string, int, Task> submit, Func<Key, KeyModifiers, Task> send, string backend)
    {
        Stage("Complete an assigned survey call and navigate to its exact source");
        const string qualified = "SignalSurvey\\Get-PSASignalReading";
        const string relativeHelper = "SignalSurvey/Modules/Public/Readings/Get-PSASignalReading.ps1";
        var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "SignalSurvey");
        var assigned = Path.Combine(fixtures, "AssignedSurvey.ps1");
        var helper = Path.Combine(fixtures, relativeHelper.Replace('/', Path.DirectorySeparatorChar));
        var saved = await File.ReadAllTextAsync(assigned);
        var proof = runspace.LatestExecutionRequestId;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Console;
        await owner.OpenFolderAsync(fixtures);
        await owner.OpenDocumentFromPathAsync(assigned);
        var draft = owner.SelectedDocument!;
        var view = await EditorAsync(draft);
        var editor = FindByName<TextEditor>(view, "Editor");
        editor.CaretOffset = saved.IndexOf("'North Lab'", StringComparison.Ordinal) + "'North".Length;
        Require(view.FocusEditor(), "Could not focus the assigned survey call.");
        await send(Key.Space, KeyModifiers.Control);
        await WaitUntilAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems.Contains("'North Ridge'"));
        await send(Key.Down, KeyModifiers.None);
        await send(Key.Tab, KeyModifiers.None);
        var expected = saved.Replace("'North Lab'", "'North Ridge'", StringComparison.Ordinal);
        await WaitUntilAsync(() => draft.Text == expected && !view.IsCompletionWindowOpen);
        editor.CaretOffset = expected.IndexOf("'North Ridge'", StringComparison.Ordinal) + 4;
        await send(Key.Space, KeyModifiers.Control | KeyModifiers.Shift);
        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<CommandSignatureCard>().Any(card =>
            card.FindControl<TextBlock>("SignatureOrigin")?.Text?.Replace('\\', '/') == "Module file | SignalSurvey | " + relativeHelper &&
            card.FindControl<TextBlock>("SignatureActiveParameter")?.Text == "-Station"));
        await CaptureAsync(window, $"{backend}-assigned-survey-signature.png");
        var call = expected.IndexOf(qualified, StringComparison.Ordinal) + "SignalSurvey\\".Length + 4;
        editor.CaretOffset = call;
        await send(Key.F12, KeyModifiers.Alt);
        await WaitUntilAsync(() => owner.SelectedDocument?.SourcePath == helper);
        var definition = FindByName<TextEditor>(await EditorAsync(owner.SelectedDocument!), "Editor");
        await WaitUntilAsync(() => definition.CaretOffset == definition.Text.IndexOf("Get-PSASignalReading", StringComparison.Ordinal));
        await send(Key.OemMinus, KeyModifiers.Control);
        await WaitUntilAsync(() => ReferenceEquals(owner.SelectedDocument, draft));
        var returned = FindByName<TextEditor>(await EditorAsync(draft), "Editor");
        await WaitUntilAsync(() => returned.CaretOffset == call);
        Require(draft.Text == expected && draft.IsDirty && await File.ReadAllTextAsync(assigned) == saved &&
            runspace.LatestExecutionRequestId == proof, "Completion or navigation changed the saved script or ran it.");
        _report["AssignedSurvey"] = new { Completion = "North Ridge", Parameter = "-Station", Definition = relativeHelper,
            ExactDraftAndCaret = true, PipelineUnchanged = true };

        Stage("Open a captured member and return to the exact parent through Properties");
        window.SetInspectorPaneWidth(268);
        await submit("""
            $member = [pscustomobject]@{ Station = 'North relay'; Channel = 7 }
            $member | Add-Member ScriptProperty Deferred { throw 'Inspector navigation must not read this' }
            [ordered]@{ "North's uplink" = $member; 'North spare' = [pscustomobject]@{ Station = 'Other relay' } }
            """, 1);
        const string filter = "North's uplink";
        const string path = "$['North''s uplink']";
        await WaitUntilAsync(() => runspace.CurrentInspectorSnapshot is { IsPreview: false } &&
            runspace.FindInlineSheetRow(path) is not null && runspace.InspectionRequest is null);
        var parent = runspace.SelectedInspectorTarget;
        var history = runspace.ResultHistory;
        var revision = runspace.LatestExecutionRequestId;
        runspace.InspectorSearchText = filter;
        var sheet = FindByName<ListBox>(window, "InspectorPropertySheetList");
        var rowModel = runspace.FindInlineSheetRow(path)!;
        sheet.ScrollIntoView(rowModel);
        await WaitUntilAsync(() => sheet.ContainerFromItem(rowModel) is ListBoxItem { Bounds.Height: > 0 });
        var row = (ListBoxItem)sheet.ContainerFromItem(rowModel)!;
        Require(row.Focus(), "Could not focus the exact collection row.");
        await send(Key.F10, KeyModifiers.Shift);
        await WaitUntilAsync(() => row.ContextMenu is { IsOpen: true } opened &&
            opened.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "Inspect as Object") && item.Bounds.Height > 0));
        var menu = row.ContextMenu!;
        var options = menu.Items.OfType<MenuItem>().ToArray();
        var inspect = options.Single(item => Equals(item.Header, "Inspect as Object"));
        for (var step = 0; step < options.Length && !inspect.IsSelected; step++)
        {
            var previouslySelected = options.FirstOrDefault(item => item.IsSelected);
            await send(Key.Down, KeyModifiers.None);
            await WaitUntilAsync(() => !menu.IsOpen ||
                options.Any(item => item.IsSelected && !ReferenceEquals(previouslySelected, item)),
                () => $"Properties menu did not accept Down. Selected: {previouslySelected?.Header}; " +
                    $"focus: {window.FocusManager?.GetFocusedElement()?.GetType().Name}");
            Require(menu.IsOpen, "Properties menu closed while navigating its actions.");
        }
        Require(inspect.IsSelected, "Native arrows did not select Inspect as Object.");
        await send(Key.Enter, KeyModifiers.None);
        await WaitUntilAsync(() => runspace.CanReturnInspectorParent &&
            window.GetVisualDescendants().OfType<Button>().Any(control =>
                control.Name == "InspectorReturnToParent" && control.IsEffectivelyVisible) &&
            runspace.InspectorEntries.Any(entry => entry.Name == "Station" && entry.DisplayValue == "North relay"),
            () => $"Inspect as Object did not activate. Menu open: {menu.IsOpen}; target: {runspace.SelectedInspectorTarget?.PickerIdentity}; " +
                $"selected row: {runspace.SelectedPropertyPath}; filter: {runspace.InspectorSearchText}; status: {runspace.InspectionStatus}; " +
                $"focus: {window.FocusManager?.GetFocusedElement()?.GetType().Name}.");
        var back = FindByName<Button>(window, "InspectorReturnToParent");
        Require(runspace.InspectorSearchText.Length == 0 &&
            runspace.InspectorEntries.Any(entry => entry.Name == "Deferred" && entry.DisplayValue.Contains("Not read")),
            "The member's properties were not loaded passively.");
        await CaptureAsync(window, $"{backend}-inspector-member-drill.png");
        Require(back.Focus(), "Could not focus Return to parent object.");
        await send(Key.Enter, KeyModifiers.None);
        await WaitUntilAsync(() => ReferenceEquals(runspace.SelectedInspectorTarget, parent) &&
            runspace.SelectedPropertyPath == path && runspace.InspectorSearchText == filter && !back.IsEffectivelyVisible);
        Require(ReferenceEquals(runspace.ResultHistory, history) && runspace.LatestExecutionRequestId == revision,
            "Member drill changed live Results or ran the command again.");
        _report["InspectorMemberDrill"] = new { ParentPath = path, ChildStation = "North relay",
            FilterRestored = true, DeferredNotRead = true, PipelineUnchanged = true };

        async Task<DocumentEditorView> EditorAsync(DocumentTabViewModel document)
        {
            await WaitUntilAsync(() => Editors().Any());
            return Editors().Single();
            IEnumerable<DocumentEditorView> Editors() => window.GetVisualDescendants().OfType<DocumentEditorView>()
                .Where(candidate => candidate.IsEffectivelyVisible && ReferenceEquals(candidate.DataContext, document));
        }
    }
}
