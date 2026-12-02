using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class SourcePublicationUiTests
{
    [AvaloniaFact]
    public async Task PublishUsesTheActiveSplitSelectionAndOneImmutableSnapshotForCopyExportAndPrint()
    {
        var token = TestContext.Current.CancellationToken;
        var scratch = Directory.CreateTempSubdirectory("psa-test-publication-");
        string? printedPath = null;
        try
        {
            var picker = new ExportPicker(scratch.FullName);
            await using (var shell = await UiTestHost.LaunchMainWindowAsync(scratch.FullName, workspacePicker: picker))
            {
                var sourceFile = Path.Combine(scratch.FullName, "HarborBriefing.ps1");
                const string saved = "'unmodified on disk'";
                await File.WriteAllTextAsync(sourceFile, saved, token);
                await shell.ViewModel.OpenDocumentFromPathAsync(sourceFile, token);
                var doc = shell.ViewModel.SelectedDocument!;
                var window = shell.Window;
                const string selected = """
                    #region @3 Harbor briefing
                    function Get-HarborBriefing {
                        param([string] $Station = 'North Pier')
                        $swell = @(1.4, 1.8, 1.5)
                        [pscustomobject]@{
                            Station = $Station
                            MeanMeters = ($swell | Measure-Object -Average).Average
                            Status = if ($swell[-1] -lt 2.0) { 'Clear' } else { 'Review' }
                            Note = 'Fuel & water < 60%'
                        }
                    }
                    Get-HarborBriefing -Station 'North Pier'
                    #endregion
                    """;
                var draft = "# OMIT THIS PRIVATE COMMENT\n\n" + selected + "\n\n'OUTSIDE SNAPSHOT'\n";
                doc.Text = draft;
                var primary = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
                primary.Select(0, 20);
                Click(UiTestHost.FindRequiredDescendant<Button>(window, "DocumentSplitButton"));
                var area = window.FindControl<DocumentAreaView>("DocumentArea")!;
                await UiTestHost.WaitForAsync(() => area.GetActiveEditorView()?.IsSecondaryPane == true);
                var secondary = UiTestHost.FindRequiredDescendant<TextEditor>(area.GetActiveEditorView()!, "Editor");
                secondary.Select(draft.IndexOf("#region", StringComparison.Ordinal), selected.Length);
                var runspace = shell.ViewModel.SelectedRunspace!;
                var execution = runspace.LatestExecutionRequestId;

                window.FindControl<MenuItem>("PublishSourceMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                var review = Assert.Single(window.OwnedWindows.OfType<SourcePublicationWindow>());
                await UiTestHost.WaitForAsync(() => Ready());
                Assert.StartsWith("Selection, lines 3 to 15", review.FindControl<TextBlock>("SourceScope")!.Text);
                Assert.Contains("Includes unsaved edits", review.FindControl<TextBlock>("SourceScope")!.Text!);
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(review, "publish-source-preview.png", shell.ContentRoot)));

                doc.Text = "'new buffer must not change the reviewed snapshot'";
                Click(Find("SourceCopyRich"));
                await UiTestHost.WaitForAsync(() => ReadStatus().StartsWith("Copied ", StringComparison.Ordinal));
                var clipboard = review.Clipboard!;
                Assert.Equal(selected, await clipboard.TryGetTextAsync());
                var htmlCopy = Encoding.UTF8.GetString((await clipboard.TryGetValueAsync(DataFormat.CreateBytesPlatformFormat(SourceRichClipboard.HtmlFormat)))!);
                var rtfCopy = Encoding.ASCII.GetString((await clipboard.TryGetValueAsync(DataFormat.CreateBytesPlatformFormat(SourceRichClipboard.RtfFormat)))!);
                Assert.Contains("&lt; 60%", htmlCopy);
                Assert.DoesNotContain("PRIVATE", htmlCopy);
                Assert.Contains("MeanMeters", rtfCopy);

                Click(Find("SourceExportHtml"));
                await UiTestHost.WaitForAsync(() => ReadStatus().StartsWith("Exported", StringComparison.Ordinal));
                var html = await File.ReadAllTextAsync(picker.Html, token);
                Assert.Contains("data-line=\"3\"", html);
                Assert.DoesNotContain("new buffer", html);
                Assert.DoesNotContain("PRIVATE", html);
                Assert.DoesNotContain(scratch.FullName, html);
                Click(Find("SourceExportHtml"));
                await UiTestHost.WaitForAsync(() => ReadStatus().Contains("already exists", StringComparison.Ordinal));
                Assert.Equal(html, await File.ReadAllTextAsync(picker.Html, token));

                Click(Find("SourceExportRtf"));
                await UiTestHost.WaitForAsync(() => ReadStatus().StartsWith("Exported", StringComparison.Ordinal));
                Assert.StartsWith(@"{\rtf1", await File.ReadAllTextAsync(picker.Rtf, token));
                if (Environment.GetEnvironmentVariable("PSA_SOURCE_PUBLICATION_SAMPLE_DIR") is { Length: > 0 } evidence)
                {
                    Directory.CreateDirectory(evidence);
                    File.Copy(picker.Html, Path.Combine(evidence, "HarborBriefing.html"), overwrite: true);
                    File.Copy(picker.Rtf, Path.Combine(evidence, "HarborBriefing.rtf"), overwrite: true);
                    await File.WriteAllTextAsync(Path.Combine(evidence, "HarborBriefing.txt"), selected, token);
                    var longText = string.Join('\n', Enumerable.Range(1, 120).Select(index => $"Write-Output 'Harbor Mark {index:D3}: North Pier \u0153'"));
                    longText += "\n# FINAL MARK " + new string('x', 170);
                    var longSample = await Task.Run(() => SourcePublisher.Prepare(new("Paginated.ps1", longText, false), token), token);
                    await File.WriteAllTextAsync(Path.Combine(evidence, "Paginated.html"), SourcePublisher.HtmlDocument(longSample), token);
                }

                review.OpenPrintFile = async path =>
                {
                    printedPath = path;
                    Assert.Equal(html, await File.ReadAllTextAsync(path, token));
                    return true;
                };
                Click(Find("SourcePrint"));
                await UiTestHost.WaitForAsync(() => ReadStatus().StartsWith("Use the browser", StringComparison.Ordinal));

                review.FindControl<CheckBox>("SourceSelectionOnly")!.IsChecked = false;
                await UiTestHost.WaitForAsync(() => Ready() && review.FindControl<TextBlock>("SourceScope")!.Text!.StartsWith("Entire document", StringComparison.Ordinal));
                var composition = Assert.IsAssignableFrom<IReadOnlyList<SourcePublicationLine>>(review.FindControl<ListBox>("SourcePreview")!.ItemsSource);
                Assert.Contains(composition[0].Runs, run => run.Text.Contains("OMIT THIS PRIVATE", StringComparison.Ordinal));
                Assert.Equal(execution, runspace.LatestExecutionRequestId);
                Assert.Equal(saved, await File.ReadAllTextAsync(sourceFile, token));
                Assert.Equal("'new buffer must not change the reviewed snapshot'", doc.Text);
                Assert.True(File.Exists(printedPath));
                Click(Find("SourceClose"));

                bool Ready() => review.FindControl<WrapPanel>("SourceActions")!.IsEnabled && Find("SourceCopyRich").IsEffectivelyEnabled;
                Button Find(string name) => review.FindControl<Button>(name)!;
                string ReadStatus() => review.FindControl<TextBlock>("SourceStatus")!.Text!;
            }
            Assert.False(File.Exists(printedPath));
        }
        finally { scratch.Delete(recursive: true); }
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private sealed class ExportPicker(string root) : IWorkspacePathPicker
    {
        public string Html => Path.Combine(root, "briefing.html");
        public string Rtf => Path.Combine(root, "briefing.rtf");
        public Task<string?> PickFolderAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickFileAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickSavePathAsync(Window owner, string suggestedName) => Task.FromResult<string?>(null);
        public Task<string?> PickSourceExportPathAsync(Window owner, string suggestedName, bool rtf) => Task.FromResult<string?>(rtf ? Rtf : Html);
    }
}
