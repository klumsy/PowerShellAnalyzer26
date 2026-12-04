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
    private async Task VerifyNativeSourceToolsAsync(MainWindow window, MainWindowViewModel owner, RunspaceTabViewModel runspace,
        string backend, Func<Window, Task> waitForInput, Func<Window, Key, KeyModifiers, Task> send, Func<Window, string, Task> type)
    {
        var execution = runspace.LatestExecutionRequestId;
        var history = runspace.ResultHistory;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Console;

        Stage("Follow a verified PowerShell overload with native Find References keys");
        var referencesFolder = CopyFixture("TypeReferences");
        var morning = Path.Combine(referencesFolder, "Morning.ps1");
        var evening = Path.Combine(referencesFolder, "Evening.ps1");
        var module = Path.Combine(referencesFolder, "RelaySamples.psm1");
        await owner.OpenFolderAsync(referencesFolder);
        await owner.OpenDocumentFromPathAsync(morning);
        var morningDraft = owner.SelectedDocument!;
        var morningSaved = morningDraft.Text;
        morningDraft.Text = morningSaved.Replace("Report(3)", "Report(4)", StringComparison.Ordinal);
        const int attempts = 3;
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            await owner.OpenDocumentFromPathAsync(morning);
            var (referenceView, referenceEditor) = await ActiveEditorAsync(morningDraft, morningDraft.Text);
            Require(referenceView.FocusEditor(), "Could not focus Morning.ps1.");
            referenceEditor.CaretOffset = referenceEditor.Text.IndexOf("Report(4)", StringComparison.Ordinal) + 2;
            await send(window, Key.F12, KeyModifiers.Shift);
            var references = await GetDialogAsync<WorkspaceReferencesWindow>(window);
            var rows = FindByName<ListBox>(references, "ReferenceList");
            try
            {
                await WaitUntilAsync(() => rows.IsKeyboardFocusWithin && rows.ItemCount == 3,
                    () => $"Find References did not become ready: list focused={rows.IsKeyboardFocusWithin}, rows={rows.ItemCount}, " +
                        $"status={FindByName<TextBlock>(references, "ReferenceStatus").Text}");
                await waitForInput(references);
            }
            catch (TimeoutException)
            {
                await CaptureAsync(references, $"{backend}-type-references-unready.png");
                throw;
            }
            Require(rows.Items.Cast<WorkspaceReference>().First() is { IsDeclaration: true, Source.Path: var declaration } && declaration == module &&
                rows.SelectedItem is WorkspaceReference { Source.Path: var firstUse } && firstUse == morning &&
                rows.Items.Cast<WorkspaceReference>().All(site => !site.Preview.Contains("calibration", StringComparison.Ordinal)),
                "Find References mixed overloads or failed to retain the queried use.");
            await send(references, Key.Down, KeyModifiers.None);
            await WaitUntilAsync(() => rows.SelectedItem is WorkspaceReference row && row.Source.Path == evening);
            var expected = (WorkspaceReference)rows.SelectedItem!;
            if (attempt == 0) await CaptureAsync(references, $"{backend}-verified-type-references.png");
            await send(references, Key.Enter, KeyModifiers.None);
            await WaitUntilAsync(() => !references.IsVisible && owner.SelectedDocument?.SourcePath == evening);
            (_, referenceEditor) = await ActiveEditorAsync(owner.SelectedDocument!, expected.Source.Text);
            await WaitUntilAsync(() => referenceEditor.TextArea.IsFocused && referenceEditor.SelectedText == "Report" &&
                referenceEditor.SelectionStart == expected.Offset);
            await waitForInput(window);
        }
        Require(morningDraft.IsDirty && await File.ReadAllTextAsync(morning) == morningSaved,
            "Opening another reference saved or discarded the calling draft.");
        _report["NativeTypeReferences"] = new { Declaration = "RelaySamples.psm1", MatchedOverload = "Report(int)",
            Caller = "Evening.ps1", ExactSelection = true, PreservedDraft = true, KeyboardHandoffs = attempts };

        Stage("Review, apply and undo an export-list rename from the Command Palette");
        var renameFolder = CopyFixture("ModuleRename");
        var report = Path.Combine(renameFolder, "Report.ps1");
        var exportList = Path.Combine(renameFolder, "PublicExports.ps1");
        var savedSources = Directory.EnumerateFiles(renameFolder, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllText);
        await owner.OpenFolderAsync(renameFolder);
        await owner.OpenDocumentFromPathAsync(report);
        var reportDraft = owner.SelectedDocument!;
        var (view, editor) = await ActiveEditorAsync(reportDraft, savedSources[report]);
        Require(view.FocusEditor(), "Could not focus the original rename caller.");
        const string originalCall = "RelayHealth\\Get-FieldPSARelayHealth";
        const string updatedCall = "RelayHealth\\Read-FieldPSARelayHealth";
        editor.CaretOffset = editor.Text.IndexOf(originalCall, StringComparison.Ordinal) + "RelayHealth\\".Length + 2;
        await ChoosePaletteAsync("Rename Symbol", "Rename Symbol...");
        var rename = await GetDialogAsync<WorkspaceReplaceWindow>(window);
        var input = FindByName<TextBox>(rename, "RenameSymbolInput");
        await WaitUntilAsync(() => input.IsFocused);
        await waitForInput(rename);
        await type(rename, "Read-PSARelayHealth");
        await WaitUntilAsync(() => input.Text == "Read-PSARelayHealth");
        await send(rename, Key.Enter, KeyModifiers.None);
        var review = (WorkspaceReplaceViewModel)rename.DataContext!;
        await WaitUntilAsync(() => review.CanApply, () => $"Rename could not be reviewed: {review.Status}");
        var metadata = review.Files.Single(file => file.RelativePath == "PublicExports.ps1");
        Require(review.Files.Count == 5 && !review.Files.Any(file => file.CanExclude) &&
            metadata.Lines.Any(line => line.After == "$script:PublicFunctions = @('Read-PSARelayHealth')"),
            "Rename preview omitted the verified five-file batch or changed the wrong export value.");
        var fileList = FindByName<ListBox>(rename, "WorkspaceReplaceFiles");
        fileList.SelectedItem = metadata;
        var preview = FindByName<ListBox>(rename, "WorkspaceReplacePreview");
        await WaitUntilAsync(() => preview.GetVisualDescendants().OfType<ListBoxItem>().Any(item =>
            item.IsEffectivelyVisible && item.Bounds.Height > 0 && Equals(item.DataContext, metadata.Lines[0])));
        await CaptureAsync(rename, $"{backend}-literal-export-rename.png");
        var apply = FindByName<Button>(rename, "ApplyWorkspaceReplaceButton");
        Require(apply.Focus(), "Could not focus Apply to Drafts.");
        await send(rename, Key.Enter, KeyModifiers.None);
        await WaitUntilAsync(() => !rename.IsVisible && owner.HasWorkspaceReplacementUndo &&
            reportDraft.Text.Contains(updatedCall, StringComparison.Ordinal));
        var listDraft = owner.Documents.Single(document => document.SourcePath == exportList);
        Require(listDraft.IsDirty && listDraft.Text.Contains("'Read-PSARelayHealth'", StringComparison.Ordinal) &&
            reportDraft.Text.Contains("FieldRelayHealth -Station", StringComparison.Ordinal) &&
            savedSources.All(pair => File.ReadAllText(pair.Key) == pair.Value),
            "Rename rewrote disk, lost the alias, or failed to update the exact list draft.");
        await ChoosePaletteAsync("Undo Rename Symbol", "Undo Rename Symbol");
        await WaitUntilAsync(() => !owner.HasWorkspaceReplacementUndo && reportDraft.Text == savedSources[report] &&
            !listDraft.IsDirty && listDraft.Text == savedSources[exportList]);
        _report["NativeLiteralExportRename"] = new { ReviewFiles = 5, ExportList = "PublicExports.ps1", AliasUnchanged = true,
            DraftsOnly = true, PaletteUndo = true };

        Stage("Edit a portable snippet and its live mirrors using native input");
        using (var seed = owner.CreateSnippetLibrary(null))
        {
            await seed.LoadAsync();
            foreach (var name in new[] { "Station-Monitor.code-snippets", "Relay-Probe.code-snippets" })
                await seed.ImportAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", name), reviewModel =>
                    Task.FromResult<IReadOnlyList<SnippetImportRow>?>(reviewModel.Rows.Where(row => row.IsIncluded && row.CanImport).ToArray()));
        }
        Require(owner.Snippets.Any(snippet => snippet.Name == "Station monitor"), "The portable fixture was not seeded in the isolated library.");
        var file = Path.Combine(renameFolder, "Dock Report.ps1");
        await File.WriteAllTextAsync(file, "");
        await owner.OpenDocumentFromPathAsync(file);
        var snippetDraft = owner.SelectedDocument!;
        (view, editor) = await ActiveEditorAsync(snippetDraft, "");
        Require(view.FocusEditor(), "Could not focus the blank snippet destination.");
        await ChoosePaletteAsync("Snippet Library", "Snippet Library...");
        var library = await GetDialogAsync<SnippetLibraryWindow>(window);
        var query = FindByName<TextBox>(library, "SnippetQuery");
        await WaitUntilAsync(() => query.IsFocused);
        await waitForInput(library);
        const string snippetName = "Station monitor";
        await type(library, snippetName);
        await WaitUntilAsync(() => query.Text == snippetName && library.DataContext is SnippetLibraryViewModel model &&
            model.CanInsert && model.Selected?.Name == snippetName);
        Require(FindByName<Button>(library, "InsertLibrarySnippetButton").Focus(), "Could not focus Insert in Editor.");
        await send(library, Key.Enter, KeyModifiers.None);
        await WaitUntilAsync(() => !library.IsVisible && editor.TextArea.IsFocused && editor.SelectedText == "StationStatus");
        await waitForInput(window);
        Require(editor.Text.StartsWith("# DOCK REPORT | STATIONSTATUS", StringComparison.Ordinal), "Filename transform lost the destination document name.");
        await type(window, "RelayHealth");
        await WaitUntilAsync(() => editor.Text.StartsWith("# DOCK REPORT | RELAYHEALTH", StringComparison.Ordinal) &&
            editor.Text.Contains("Monitor = 'relayhealth'", StringComparison.Ordinal) && editor.Text.EndsWith("Get-RelayHealth", StringComparison.Ordinal));
        await send(window, Key.Tab, KeyModifiers.None);
        await WaitUntilAsync(() => editor.SelectedText == "North Dock");
        await CaptureAsync(window, $"{backend}-portable-snippet-transforms.png");
        await send(window, Key.Tab, KeyModifiers.None);
        await WaitUntilAsync(() => editor.SelectedText.Length == 0 &&
            editor.CaretOffset == editor.Text.LastIndexOf("Get-RelayHealth", StringComparison.Ordinal));
        Require(await File.ReadAllTextAsync(file) == "" && runspace.LatestExecutionRequestId == execution &&
            ReferenceEquals(runspace.ResultHistory, history), "A source tool executed or saved the draft.");
        _report["NativeSnippetTransforms"] = new { FilenameBanner = "DOCK REPORT", LinkedFunctionName = "RelayHealth",
            LiveCaseMirrors = true, FinalCursor = true, NoExecutionOrSave = true };

        Stage("Edit a nested snippet field with native keys and follow its parent mirrors");
        var nestedFile = Path.Combine(renameFolder, "Nested Relay.ps1");
        await File.WriteAllTextAsync(nestedFile, "");
        await owner.OpenDocumentFromPathAsync(nestedFile);
        (view, editor) = await ActiveEditorAsync(owner.SelectedDocument!, "");
        Require(view.FocusEditor(), "Could not focus the nested snippet destination.");
        await ChoosePaletteAsync("Snippet Library", "Snippet Library...");
        library = await GetDialogAsync<SnippetLibraryWindow>(window);
        query = FindByName<TextBox>(library, "SnippetQuery");
        await WaitUntilAsync(() => query.IsFocused);
        await waitForInput(library);
        await type(library, "Relay probe");
        await WaitUntilAsync(() => query.Text == "Relay probe" && library.DataContext is SnippetLibraryViewModel model &&
            model.CanInsert && model.Selected?.Name == "Relay probe");
        Require(FindByName<Button>(library, "InsertLibrarySnippetButton").Focus(), "Could not focus Insert for the nested snippet.");
        await send(library, Key.Enter, KeyModifiers.None);
        await WaitUntilAsync(() => !library.IsVisible && editor.TextArea.IsFocused && editor.SelectedText == "Get-RelayHealth");
        await waitForInput(window);
        await send(window, Key.Tab, KeyModifiers.None);
        await WaitUntilAsync(() => editor.SelectedText == "RelayHealth");
        await send(window, Key.Tab, KeyModifiers.None);
        await WaitUntilAsync(() => editor.SelectedText == "Relay");
        await type(window, "Harbor");
        await WaitUntilAsync(() => editor.Text.StartsWith("# GET-HARBORHEALTH", StringComparison.Ordinal) &&
            editor.Text.Contains("Probe = 'HarborHealth'", StringComparison.Ordinal) && editor.Text.EndsWith("Get-HarborHealth", StringComparison.Ordinal));
        await CaptureAsync(window, $"{backend}-nested-snippet-mirrors.png");
        await send(window, Key.Tab, KeyModifiers.None);
        await WaitUntilAsync(() => editor.SelectedText == "North Dock");
        await send(window, Key.Tab, KeyModifiers.None);
        await WaitUntilAsync(() => editor.SelectionLength == 0 && editor.CaretOffset == editor.Text.Length);
        Require(await File.ReadAllTextAsync(nestedFile) == "" && runspace.LatestExecutionRequestId == execution &&
            ReferenceEquals(runspace.ResultHistory, history), "Nested snippet typing saved or executed the draft.");
        _report["NativeNestedSnippet"] = new { Edited = "Harbor", FullCommand = "Get-HarborHealth", ParentMirrors = true,
            UsedAllNestedStops = true, FinalCursor = true, NoExecutionOrSave = true };

        string CopyFixture(string name)
        {
            var origin = Path.Combine(AppContext.BaseDirectory, "Fixtures", name);
            var target = Directory.CreateDirectory(Path.Combine(scratch, name)).FullName;
            foreach (var source in Directory.EnumerateFiles(origin, "*", SearchOption.AllDirectories))
            {
                var destination = Path.Combine(target, Path.GetRelativePath(origin, source));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(source, destination);
            }
            return target;
        }

        async Task<(DocumentEditorView View, TextEditor Editor)> ActiveEditorAsync(DocumentTabViewModel document, string text)
        {
            await WaitUntilAsync(() => Editors().Any(candidate => candidate.FindControl<TextEditor>("Editor")?.Text == text));
            var active = Editors().Single();
            return (active, FindByName<TextEditor>(active, "Editor"));
            IEnumerable<DocumentEditorView> Editors() => window.GetVisualDescendants().OfType<DocumentEditorView>()
                .Where(candidate => candidate.IsEffectivelyVisible && ReferenceEquals(candidate.DataContext, document));
        }

        async Task ChoosePaletteAsync(string phrase, string title)
        {
            await waitForInput(window);
            await send(window, Key.P, KeyModifiers.Control | KeyModifiers.Shift);
            var palette = await GetDialogAsync<CommandPaletteWindow>(window);
            var box = FindByName<TextBox>(palette, "PaletteQuery");
            await WaitUntilAsync(() => box.IsFocused);
            await waitForInput(palette);
            await type(palette, phrase);
            await WaitUntilAsync(() => box.Text == phrase && palette.DataContext is CommandPaletteViewModel model &&
                model.CanRun && model.Selected?.Title == title,
                () => $"Command Palette did not select '{title}': {((CommandPaletteViewModel)palette.DataContext!).Selected?.Title}");
            await send(palette, Key.Enter, KeyModifiers.None);
            await WaitUntilAsync(() => !palette.IsVisible);
        }
    }
}
