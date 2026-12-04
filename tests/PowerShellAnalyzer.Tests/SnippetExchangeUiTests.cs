using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class SnippetExchangeUiTests
{
    [AvaloniaFact]
    public async Task ReviewImportExportRestartAndEditExactNumberedFields()
    {
        var token = TestContext.Current.CancellationToken;
        var temp = Directory.CreateTempSubdirectory("psa-portable-snippets-ui-");
        try
        {
            var importPath = Path.Combine(temp.FullName, "routes.code-snippets");
            var exportPath = Path.Combine(temp.FullName, "saved.code-snippets");
            var profile = Path.Combine(temp.FullName, "Profile");
            await File.WriteAllTextAsync(importPath, VsCodeSnippetExchangeTests.ImportSource, token);
            var paths = new ExchangePicker(importPath, exportPath);
            await using (var shell = await UiTestHost.LaunchMainWindowAsync(profile, workspacePicker: paths))
            {
                var original = shell.ViewModel.SelectedDocument!;
                var savedText = original.Text;
                var library = await OpenLibraryAsync(shell.Window);
                var libraryModel = Assert.IsType<SnippetLibraryViewModel>(library.DataContext);
                Raise(library, "ImportSnippetsButton");
                await UiTestHost.WaitForAsync(() => library.OwnedWindows.OfType<SnippetImportReviewWindow>().Any());
                var review = Assert.Single(library.OwnedWindows.OfType<SnippetImportReviewWindow>());
                var model = Assert.IsType<SnippetImportReview>(review.DataContext);
                Assert.Equal(5, model.Rows.Count);
                Assert.True(model.Rows[0].IsIncluded);
                Assert.True(model.Rows[1].IsIncluded);
                Assert.False(model.Rows[2].CanImport);
                Assert.Contains("already", model.Rows[2].Status);
                Assert.Contains("Editor variables", model.Rows[3].Status);
                Assert.Contains("Not scoped", model.Rows[4].Status);
                Assert.Empty((await new JsonUserSnippetStore().ReadAsync(profile, token)).Entries);
                var preview = review.FindControl<TextEditor>("SnippetImportPreview")!;
                await UiTestHost.WaitForAsync(() => preview.Text?.Contains("Write-Output 'North: North'", StringComparison.Ordinal) == true);
                model.Rows[1].IsIncluded = false;
                Assert.Contains("1 selected", model.Summary);
                review.Width = 690;
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(review, "snippet-exchange-import-review.png", shell.ContentRoot)));
                Raise(review, "ConfirmSnippetImport");
                await UiTestHost.WaitForAsync(() => !review.IsVisible && libraryModel.CanExport && libraryModel.Selected?.Name == "Route report");
                Assert.Single((await new JsonUserSnippetStore().ReadAsync(profile, token)).Entries);
                Assert.Equal(savedText, original.Text);
                Assert.Single(libraryModel.Rows.Where(row => row.PersonalId.HasValue));
                Raise(library, "ExportSnippetsButton");
                await UiTestHost.WaitForAsync(() => libraryModel.Status.StartsWith("Exported", StringComparison.Ordinal));
                Assert.Equal("Route report", Assert.Single(await new VsCodeSnippetExchange().ReadAsync(exportPath, token)).Name);
                library.Close();
            }

            await using var reopened = await UiTestHost.LaunchMainWindowAsync(profile);
            var editorWindow = reopened.Window;
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorWindow, "Editor");
            var draft = reopened.ViewModel.SelectedDocument!;
            draft.Text = "";
            await UiTestHost.WaitForAsync(() => editor.Text.Length == 0);
            var reopenedLibrary = await OpenLibraryAsync(editorWindow);
            var reopenedModel = Assert.IsType<SnippetLibraryViewModel>(reopenedLibrary.DataContext);
            reopenedLibrary.FindControl<TextBox>("SnippetQuery")!.Text = "route-report";
            await UiTestHost.WaitForAsync(() => reopenedModel.Rows.Count == 1 && reopenedModel.CanInsert);
            Raise(reopenedLibrary, "InsertLibrarySnippetButton");
            await UiTestHost.WaitForAsync(() => !reopenedLibrary.IsVisible && editor.TextArea.IsFocused &&
                editor.SelectedText == "North" && editor.SelectionStart > editor.Text.IndexOf("Write-Output", StringComparison.Ordinal));
            editorWindow.KeyTextInput("East");
            Assert.Contains("Write-Output 'East: North'", editor.Text);
            Assert.Contains("# A report for North", editor.Text);
            PressTab(editorWindow);
            Assert.Equal("North", editor.SelectedText);
            Assert.True(editor.SelectionStart < editor.Text.IndexOf("Write-Output", StringComparison.Ordinal));
            editorWindow.KeyTextInput("South");
            Assert.Contains("# A report for South", editor.Text);
            Assert.Contains("Write-Output 'East: South'", editor.Text);
            Assert.Contains("Write-Output '$literal'", editor.Text);
            PressTab(editorWindow);
            Assert.Equal(editor.Text.IndexOf("# end of report", StringComparison.Ordinal), editor.CaretOffset);
            Assert.Empty(editor.SelectedText);
            Assert.DoesNotContain(reopened.ViewModel.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count > 0);
        }
        finally { temp.Delete(recursive: true); }
    }

    [AvaloniaTheory]
    [InlineData("Write-Output '$1$0'", 1)]
    [InlineData("Write-Output '$0$1'", 0)]
    public async Task FinalCursorStaysOnTheCorrectSideOfAnInitiallyEmptyField(string body, int after)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView, "Editor");
        shell.ViewModel.SelectedDocument!.Text = "";
        await UiTestHost.WaitForAsync(() => editor.Text == "");
        Assert.True(editor.TextArea.Focus());
        editorView.InsertSnippet(new SnippetDefinition("Numbered", "", body, UsesTabStops: true));
        Assert.Equal("Write-Output '".Length, editor.CaretOffset);
        shell.Window.KeyTextInput("North");
        Assert.Equal("Write-Output 'North'", editor.Text);
        PressTab(shell.Window);
        Assert.Equal("Write-Output '".Length + after * "North".Length, editor.CaretOffset);
        Assert.False(UiTestHost.FindRequiredDescendant<TextBlock>(editorView, "SnippetModeStatus").IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task ImportsChoicesAndWrapsTheCurrentSelectionWithoutRunningTheDraft()
    {
        var token = TestContext.Current.CancellationToken;
        var temp = Directory.CreateTempSubdirectory("psa-context-snippet-ui-");
        try
        {
            var importPath = Path.Combine(TestPaths.FindRepoRoot(), "scripts", "Survey.code-snippets");
            var file = Path.Combine(temp.FullName, "Relay Survey.ps1");
            const string source = "function Test-Relay {\n    Write-Output 'Alder Dock'\n    Write-Output 'Briar Wharf'\n}\n";
            await File.WriteAllTextAsync(file, source, token);
            var paths = new ExchangePicker(importPath, Path.Combine(temp.FullName, "saved.code-snippets"));
            await using var shell = await UiTestHost.LaunchMainWindowAsync(Path.Combine(temp.FullName, "Profile"), workspacePicker: paths);
            var window = shell.Window;
            window.Width = 1150;
            window.Height = 820;
            await shell.ViewModel.OpenDocumentFromPathAsync(file, token);
            var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
            var editor = editorView.FindControl<TextEditor>("Editor")!;
            var picker = editorView.FindControl<Popup>("SnippetChoicePopup")!;
            var choiceList = editorView.FindControl<ListBox>("SnippetChoiceList")!;
            await UiTestHost.WaitForAsync(() => editor.Text == source);
            Assert.True(editor.TextArea.Focus());
            var start = source.IndexOf("Write-Output", StringComparison.Ordinal);
            editor.Select(start, source.IndexOf("\n}", StringComparison.Ordinal) - start);

            var library = await OpenLibraryAsync(window);
            Raise(library, "ImportSnippetsButton");
            await UiTestHost.WaitForAsync(() => library.OwnedWindows.OfType<SnippetImportReviewWindow>().Any());
            var review = Assert.Single(library.OwnedWindows.OfType<SnippetImportReviewWindow>());
            var model = Assert.IsType<SnippetImportReview>(review.DataContext);
            Assert.True(Assert.Single(model.Rows).CanImport);
            var preview = review.FindControl<TextEditor>("SnippetImportPreview")!;
            await UiTestHost.WaitForAsync(() => preview.Text.Contains("<selection>", StringComparison.Ordinal));
            Assert.Contains("<filename base>", preview.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("Alder Dock", preview.Text, StringComparison.Ordinal);
            Raise(review, "ConfirmSnippetImport");
            var libraryModel = Assert.IsType<SnippetLibraryViewModel>(library.DataContext);
            await UiTestHost.WaitForAsync(() => !review.IsVisible && libraryModel.CanInsert && libraryModel.Selected?.Name == "Survey region");
            Raise(library, "InsertLibrarySnippetButton");
            await UiTestHost.WaitForAsync(() => picker.IsOpen && editor.TextArea.IsFocused && editor.SelectedText == "1");
            Assert.Equal(3, choiceList.ItemCount);
            Assert.Contains("    #region @1 Survey: Relay Survey", editor.Text, StringComparison.Ordinal);
            Assert.Contains("        Write-Output 'Alder Dock'\n        Write-Output 'Briar Wharf'", editor.Text, StringComparison.Ordinal);
            Press(window, Key.Down, PhysicalKey.ArrowDown);
            PressTab(window);
            Assert.True(picker.IsOpen);
            Assert.Equal("Survey", editor.SelectedText);
            Assert.Contains("#region @2 Survey", editor.Text, StringComparison.Ordinal);
            Press(window, Key.End, PhysicalKey.End);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "snippet-survey-choices.png", shell.ContentRoot)));
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.False(picker.IsOpen);
            Assert.Equal("Report", editor.SelectedText);
            Assert.Contains("# Report finished", editor.Text, StringComparison.Ordinal);

            Press(window, Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Alt);
            Assert.True(picker.IsOpen);
            Assert.Equal(2, choiceList.SelectedIndex);
            Press(window, Key.Escape, PhysicalKey.Escape);
            Assert.False(picker.IsOpen);
            window.KeyTextInput("Signal check");
            Assert.Contains("# Signal check finished", editor.Text, StringComparison.Ordinal);
            PressTab(window);
            Assert.False(picker.IsOpen);
            Assert.Empty(editor.SelectedText);
            Assert.Contains("#endregion\n", editor.Text[..editor.CaretOffset], StringComparison.Ordinal);
            Assert.Equal(source, await File.ReadAllTextAsync(file, token));
            Assert.DoesNotContain(shell.ViewModel.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
        }
        finally { temp.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task ImportsFilenameAndLiveFieldTransformsWithoutRunningTheDraft()
    {
        var token = TestContext.Current.CancellationToken;
        var temp = Directory.CreateTempSubdirectory("psa-transform-snippet-ui-");
        try
        {
            var importPath = Path.Combine(TestPaths.FindRepoRoot(), "scripts", "Station-Monitor.code-snippets");
            var exportPath = Path.Combine(temp.FullName, "saved.code-snippets");
            var file = Path.Combine(temp.FullName, "Dock Report.ps1");
            await File.WriteAllTextAsync(file, "", token);
            var paths = new ExchangePicker(importPath, exportPath);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(Path.Combine(temp.FullName, "Profile"), workspacePicker: paths);
            var window = shell.Window;
            window.Width = 1150;
            window.Height = 820;
            await shell.ViewModel.OpenDocumentFromPathAsync(file, token);
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
            await UiTestHost.WaitForAsync(() => editor.Text.Length == 0);
            Assert.True(editor.TextArea.Focus());

            var library = await OpenLibraryAsync(window);
            var libraryModel = Assert.IsType<SnippetLibraryViewModel>(library.DataContext);
            Raise(library, "ImportSnippetsButton");
            await UiTestHost.WaitForAsync(() => library.OwnedWindows.OfType<SnippetImportReviewWindow>().Any());
            var review = Assert.Single(library.OwnedWindows.OfType<SnippetImportReviewWindow>());
            var model = Assert.IsType<SnippetImportReview>(review.DataContext);
            Assert.True(Assert.Single(model.Rows).CanImport);
            Assert.Contains("# <FILENAME BASE> | STATIONSTATUS", review.FindControl<TextEditor>("SnippetImportPreview")!.Text);
            Assert.Empty(editor.Text);
            Raise(review, "ConfirmSnippetImport");
            await UiTestHost.WaitForAsync(() => !review.IsVisible && libraryModel.CanInsert && libraryModel.CanExport);
            Raise(library, "ExportSnippetsButton");
            await UiTestHost.WaitForAsync(() => libraryModel.Status.StartsWith("Exported", StringComparison.Ordinal));
            var exchange = new VsCodeSnippetExchange();
            var exported = Assert.Single(await exchange.ReadAsync(exportPath, token));
            Assert.Equal(2, exported.FieldCount);
            Assert.Equal(Assert.Single(await exchange.ReadAsync(importPath, token)).Definition!.ScriptText, exported.Definition!.ScriptText);

            Raise(library, "InsertLibrarySnippetButton");
            await UiTestHost.WaitForAsync(() => !library.IsVisible && editor.TextArea.IsFocused && editor.SelectedText == "StationStatus");
            Assert.StartsWith("# DOCK REPORT | STATIONSTATUS", editor.Text);
            window.KeyTextInput("RelayHealth");
            Assert.StartsWith("# DOCK REPORT | RELAYHEALTH", editor.Text);
            Assert.Contains("Monitor = 'relayhealth'", editor.Text);
            Assert.EndsWith("Get-RelayHealth", editor.Text);
            PressTab(window);
            Assert.Equal("North Dock", editor.SelectedText);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "snippet-station-monitor-transforms.png", shell.ContentRoot)));
            PressTab(window);
            Assert.Equal(editor.Text.LastIndexOf("Get-RelayHealth", StringComparison.Ordinal), editor.CaretOffset);
            Assert.Empty(editor.SelectedText);
            Assert.Empty(await File.ReadAllTextAsync(file, token));
            Assert.DoesNotContain(shell.ViewModel.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
        }
        finally { temp.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task TransformMirrorCanShrinkToEmptyAndGrowAgainBeforeItsSource()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = editorView.FindControl<TextEditor>("Editor")!;
        shell.ViewModel.SelectedDocument!.Text = "";
        await UiTestHost.WaitForAsync(() => editor.Text == "");
        Assert.True(editor.TextArea.Focus());
        editorView.InsertSnippet(new("Transform", "", "[${1/^(x*)y?$/$1/}]: ${1:y}$0!", UsesTabStops: true));
        Assert.Equal("[]: y!", editor.Text);
        shell.Window.KeyTextInput("x");
        Assert.Equal("[x]: x!", editor.Text);
        editor.Select(editor.Text.LastIndexOf('x'), 1);
        shell.Window.KeyTextInput("y");
        Assert.Equal("[]: y!", editor.Text);
        editor.Select(editor.Text.LastIndexOf('y'), 1);
        shell.Window.KeyTextInput("xx");
        Assert.Equal("[xx]: xx!", editor.Text);
        PressTab(shell.Window);
        Assert.Equal(editor.Text.Length - 1, editor.CaretOffset);
    }

    [AvaloniaFact]
    public async Task ImportsAdjacentEditableAndMirroredFieldsWithoutChangingNeighborText()
    {
        var token = TestContext.Current.CancellationToken;
        var temp = Directory.CreateTempSubdirectory("psa-adjacent-snippet-");
        try
        {
            var import = Path.Combine(TestPaths.FindRepoRoot(), "scripts", "Relay-Command.code-snippets");
            var export = Path.Combine(temp.FullName, "export.code-snippets");
            await using var shell = await UiTestHost.LaunchMainWindowAsync(Path.Combine(temp.FullName, "Profile"),
                workspacePicker: new ExchangePicker(import, export));
            var window = shell.Window;
            window.Width = 1100;
            window.Height = 800;
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
            shell.ViewModel.SelectedDocument!.Text = "";
            await UiTestHost.WaitForAsync(() => editor.Text == "");
            var library = await OpenLibraryAsync(window);
            Raise(library, "ImportSnippetsButton");
            await UiTestHost.WaitForAsync(() => library.OwnedWindows.OfType<SnippetImportReviewWindow>().Any());
            var review = Assert.Single(library.OwnedWindows.OfType<SnippetImportReviewWindow>());
            Assert.True(Assert.Single(Assert.IsType<SnippetImportReview>(review.DataContext).Rows).CanImport);
            Raise(review, "ConfirmSnippetImport");
            var model = Assert.IsType<SnippetLibraryViewModel>(library.DataContext);
            await UiTestHost.WaitForAsync(() => !review.IsVisible && model.CanInsert && model.CanExport);
            Raise(library, "ExportSnippetsButton");
            await UiTestHost.WaitForAsync(() => model.Status.StartsWith("Exported", StringComparison.Ordinal));
            var exchange = new VsCodeSnippetExchange();
            Assert.Equal(Assert.Single(await exchange.ReadAsync(import, token)).Definition!.ScriptText,
                Assert.Single(await exchange.ReadAsync(export, token)).Definition!.ScriptText);

            Raise(library, "InsertLibrarySnippetButton");
            await UiTestHost.WaitForAsync(() => !library.IsVisible && editor.TextArea.IsFocused && editor.SelectedText == "Get");
            window.KeyTextInput("W");
            window.KeyTextInput("atch");
            Assert.StartsWith("# Command: WATCH-relayhealth\nfunction Watch-RelayHealth", editor.Text);
            PressTab(window);
            Assert.Equal("-RelayHealth", editor.SelectedText);
            window.KeyTextInput("-Signal");
            Assert.StartsWith("# Command: WATCH-signal\nfunction Watch-Signal", editor.Text);
            Assert.Contains("Command = 'Watch-Signal'", editor.Text);
            Assert.EndsWith("Watch-Signal", editor.Text);
            await UiTestHost.CaptureAsync(window, "snippet-adjacent-relay-command.png", shell.ContentRoot);
            Press(window, Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
            Assert.StartsWith("# Command: WATCH-relayhealth\nfunction Watch-RelayHealth", editor.Text);
            Assert.EndsWith("Watch-RelayHealth", editor.Text);
            Assert.DoesNotContain(shell.ViewModel.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
        }
        finally { temp.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task EmptyAdjacentFieldsRetainIndependentCaretPositionsThroughEdits()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = view.FindControl<TextEditor>("Editor")!;
        shell.ViewModel.SelectedDocument!.Text = "";
        await UiTestHost.WaitForAsync(() => editor.Text.Length == 0);
        view.InsertSnippet(new("Adjacent", "", "${1:A}$0$2$1$2", UsesTabStops: true));
        Assert.Equal("A", editor.SelectedText);
        Press(shell.Window, Key.Back, PhysicalKey.Backspace);
        Assert.Empty(editor.Text);
        PressTab(shell.Window);
        shell.Window.KeyTextInput("B");
        shell.Window.KeyTextInput("c");
        Assert.Equal("BcBc", editor.Text);
        Press(shell.Window, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Equal(0, editor.CaretOffset);
        shell.Window.KeyTextInput("X");
        Assert.Equal("XBcXBc", editor.Text);
        PressTab(shell.Window);
        Assert.Equal("Bc", editor.SelectedText);
        PressTab(shell.Window);
        Assert.Equal(1, editor.CaretOffset);
        Assert.Empty(editor.SelectedText);
        Assert.False(UiTestHost.FindRequiredDescendant<TextBlock>(view, "SnippetModeStatus").IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task AcceptsAnAdjacentChoiceAndStopsLinkingWhenAnEditCrossesTwoFields()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = view.FindControl<TextEditor>("Editor")!;
        var popup = view.FindControl<Popup>("SnippetChoicePopup")!;
        shell.ViewModel.SelectedDocument!.Text = "";
        await UiTestHost.WaitForAsync(() => editor.Text.Length == 0);
        view.InsertSnippet(new("Adjacent choice", "", "${1|Get,Read|}${2:-Relay} # $1$2$0", UsesTabStops: true));
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Press(shell.Window, Key.Down, PhysicalKey.ArrowDown);
        Press(shell.Window, Key.Enter, PhysicalKey.Enter);
        Assert.Equal("Read-Relay # Read-Relay", editor.Text);
        Assert.Equal("Read", editor.SelectedText);
        PressTab(shell.Window);
        Assert.Equal("-Relay", editor.SelectedText);
        editor.Select(0, "Read-Relay".Length);
        shell.Window.KeyTextInput("Get-Signal");
        Assert.Equal("Get-Signal # Read-Relay", editor.Text);
        Assert.False(popup.IsOpen);
        Assert.False(UiTestHost.FindRequiredDescendant<TextBlock>(view, "SnippetModeStatus").IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task ImportedNestedDefaultsUpdateAncestorMirrorsAndUndoTogether()
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("psa-nested-snippet-");
        try
        {
            var import = Path.Combine(TestPaths.FindRepoRoot(), "scripts", "Relay-Probe.code-snippets");
            var export = Path.Combine(folder.FullName, "export.code-snippets");
            await using var shell = await UiTestHost.LaunchMainWindowAsync(Path.Combine(folder.FullName, "Profile"),
                workspacePicker: new ExchangePicker(import, export));
            var window = shell.Window;
            window.Width = 1120;
            window.Height = 800;
            var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
            var editor = view.FindControl<TextEditor>("Editor")!;
            shell.ViewModel.SelectedDocument!.Text = "";
            await UiTestHost.WaitForAsync(() => editor.Text == "");
            var library = await OpenLibraryAsync(window);
            Raise(library, "ImportSnippetsButton");
            await UiTestHost.WaitForAsync(() => library.OwnedWindows.OfType<SnippetImportReviewWindow>().Any());
            var review = Assert.Single(library.OwnedWindows.OfType<SnippetImportReviewWindow>());
            Assert.True(Assert.Single(Assert.IsType<SnippetImportReview>(review.DataContext).Rows).CanImport);
            Assert.Contains("function Get-RelayHealth", review.FindControl<TextEditor>("SnippetImportPreview")!.Text);
            Raise(review, "ConfirmSnippetImport");
            var model = Assert.IsType<SnippetLibraryViewModel>(library.DataContext);
            await UiTestHost.WaitForAsync(() => !review.IsVisible && model.CanInsert && model.CanExport);
            Raise(library, "ExportSnippetsButton");
            await UiTestHost.WaitForAsync(() => model.Status.StartsWith("Exported", StringComparison.Ordinal));
            var exchange = new VsCodeSnippetExchange();
            Assert.Equal(Assert.Single(await exchange.ReadAsync(import, token)).Definition!.ScriptText,
                Assert.Single(await exchange.ReadAsync(export, token)).Definition!.ScriptText);

            Raise(library, "InsertLibrarySnippetButton");
            await UiTestHost.WaitForAsync(() => !library.IsVisible && editor.TextArea.IsFocused && editor.SelectedText == "Get-RelayHealth");
            var original = editor.Text;
            PressTab(window);
            Assert.Equal("RelayHealth", editor.SelectedText);
            PressTab(window);
            Assert.Equal("Relay", editor.SelectedText);
            window.KeyTextInput("Beacon");
            Assert.StartsWith("# GET-BEACONHEALTH\nfunction Get-BeaconHealth", editor.Text);
            Assert.Contains("Probe = 'BeaconHealth'", editor.Text);
            Assert.EndsWith("Get-BeaconHealth", editor.Text);
            await UiTestHost.CaptureAsync(window, "snippet-nested-relay-probe.png", shell.ContentRoot);
            Press(window, Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
            Assert.Equal(original, editor.Text);
            Assert.DoesNotContain(shell.ViewModel.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
        }
        finally { folder.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task ReplacingAParentSkipsRetiredChildrenAndMovesAnEnclosedFinalCaret()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = view.FindControl<TextEditor>("Editor")!;
        shell.ViewModel.SelectedDocument!.Text = "";
        await UiTestHost.WaitForAsync(() => editor.Text == "");
        view.InsertSnippet(new("Nested", "", "${1:Get-${2:Relay}$0Health} # $1 $2 ${3:Next}", UsesTabStops: true));
        Assert.Equal("Get-RelayHealth", editor.SelectedText);
        shell.Window.KeyTextInput("Read-Site");
        Assert.Equal("Read-Site # Read-Site Relay Next", editor.Text);
        PressTab(shell.Window);
        Assert.Equal("Next", editor.SelectedText);
        PressTab(shell.Window);
        Assert.Equal("Read-Site".Length, editor.CaretOffset);
        Assert.Empty(editor.SelectedText);
        Assert.False(UiTestHost.FindRequiredDescendant<TextBlock>(view, "SnippetModeStatus").IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task NestedRangesTrackCrLfAndIndentationAndAnEmptyChildCanGrowAtTheParentEnd()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = view.FindControl<TextEditor>("Editor")!;
        const string source = "# Head\r\n    \r\n# Tail";
        shell.ViewModel.SelectedDocument!.Text = source;
        await UiTestHost.WaitForAsync(() => editor.Text == source);
        editor.CaretOffset = source.IndexOf("\r\n# Tail", StringComparison.Ordinal);
        view.InsertSnippet(new("Nested", "", "${1:Write-Output\n$2} # $1$0", UsesTabStops: true));
        Assert.Equal("Write-Output\r\n    ", editor.SelectedText);
        PressTab(shell.Window);
        Assert.Empty(editor.SelectedText);
        shell.Window.KeyTextInput("'Ready'");
        Assert.Equal("# Head\r\n    Write-Output\r\n    'Ready' # Write-Output\r\n    'Ready'\r\n# Tail", editor.Text);
        PressTab(shell.Window);
        Assert.Equal(editor.Text.IndexOf("\r\n# Tail", StringComparison.Ordinal), editor.CaretOffset);
    }

    [AvaloniaFact]
    public async Task AChildMirrorInsideAnotherParentUpdatesThatParentsExternalMirror()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = view.FindControl<TextEditor>("Editor")!;
        shell.ViewModel.SelectedDocument!.Text = "";
        await UiTestHost.WaitForAsync(() => editor.Text.Length == 0);
        view.InsertSnippet(new("Nested", "", "${1:A-${2:old}} / ${3:B-$1} / $3 / $2$0", UsesTabStops: true));
        Assert.Equal("A-old / B-A-old / B-A-old / old", editor.Text);
        PressTab(shell.Window);
        Assert.Equal("old", editor.SelectedText);
        shell.Window.KeyTextInput("longer");
        Assert.Equal("A-longer / B-A-longer / B-A-longer / longer", editor.Text);
        PressTab(shell.Window);
        Assert.Equal("B-A-longer", editor.SelectedText);
        Press(shell.Window, Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        Assert.Equal("A-old / B-A-old / B-A-old / old", editor.Text);
    }

    [AvaloniaFact]
    public async Task ClickSelectsAChoiceWithoutStealingEditorFocusOrEndingTheFieldSession()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = editorView.FindControl<TextEditor>("Editor")!;
        var popup = editorView.FindControl<Popup>("SnippetChoicePopup")!;
        var list = editorView.FindControl<ListBox>("SnippetChoiceList")!;
        shell.ViewModel.SelectedDocument!.Text = "";
        await UiTestHost.WaitForAsync(() => editor.Text == "");
        Assert.True(editor.TextArea.Focus());
        editorView.InsertSnippet(new("Choice", "", "Write-Output '${1|North,South|}' # $1\n$0", UsesTabStops: true));
        await UiTestHost.WaitForAsync(() => popup.IsOpen && list.GetVisualDescendants().OfType<ListBoxItem>().Any(item => item.IsEffectivelyVisible));
        var choice = list.GetVisualDescendants().OfType<ListBoxItem>().Single(item => item.DataContext?.ToString() == "South");
        var point = choice.TranslatePoint(new Point(12, choice.Bounds.Height / 2), window);
        Assert.NotNull(point);
        window.MouseMove(point.Value);
        window.MouseDown(point.Value, MouseButton.Left);
        window.MouseUp(point.Value, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => !popup.IsOpen && editor.Text == "Write-Output 'South' # South\n");
        Assert.True(editor.TextArea.IsFocused);
        Assert.Equal("South", editor.SelectedText);
        PressTab(window);
        Assert.Equal(editor.Text.Length, editor.CaretOffset);
    }

    private static async Task<SnippetLibraryWindow> OpenLibraryAsync(Window window)
    {
        window.FindControl<MenuItem>("SnippetLibraryMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<SnippetLibraryWindow>()
            .Any(library => library.FindControl<Button>("ImportSnippetsButton")!.IsEnabled));
        return window.OwnedWindows.OfType<SnippetLibraryWindow>().Single();
    }

    private static void Raise(Window window, string name) =>
        window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void PressTab(Window window)
    {
        Press(window, Key.Tab, PhysicalKey.Tab);
    }

    private static void Press(Window window, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physicalKey, null);
        window.KeyRelease(key, modifiers, physicalKey, null);
    }

    private sealed class ExchangePicker(string importPath, string exportPath) : IWorkspacePathPicker
    {
        public Task<string?> PickFolderAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickFileAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickSavePathAsync(Window owner, string suggestedName) => Task.FromResult<string?>(null);
        public Task<string?> PickSnippetExchangePathAsync(Window owner, bool export) => Task.FromResult<string?>(export ? exportPath : importPath);
    }
}
