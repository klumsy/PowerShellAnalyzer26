using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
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
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
    }

    private sealed class ExchangePicker(string importPath, string exportPath) : IWorkspacePathPicker
    {
        public Task<string?> PickFolderAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickFileAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickSavePathAsync(Window owner, string suggestedName) => Task.FromResult<string?>(null);
        public Task<string?> PickSnippetExchangePathAsync(Window owner, bool export) => Task.FromResult<string?>(export ? exportPath : importPath);
    }
}
