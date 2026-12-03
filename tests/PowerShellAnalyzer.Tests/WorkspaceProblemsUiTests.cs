using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Folding;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceProblemsUiTests
{
    [AvaloniaFact]
    public async Task ProblemsSearchesOpenDraftsAndNavigatesTheExactDuplicateFileAndFold()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-problems-");
        try
        {
            var north = Path.Combine(root.CreateSubdirectory("North relay").FullName, "Probe.ps1");
            var south = Path.Combine(root.CreateSubdirectory("South relay").FullName, "Probe.ps1");
            await File.WriteAllTextAsync(north, """
                #region North sensor
                if ($true) {
                    Write-Output @
                }
                #endregion
                #region Unrelated
                'leave this folded'
                #endregion
                """, token);
            await File.WriteAllTextAsync(south, "# South sensor\nWrite-Output @", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            var window = shell.Window;
            window.Width = 700;
            window.Height = 560;
            vm.AutoParse = false;
            await vm.OpenDocumentFromPathAsync(north, token);
            await vm.ParseDocumentCommand.ExecuteAsync(null);
            var target = vm.SelectedDocument!;
            var targetIssue = Assert.Single(target.ParseIssues);
            var area = window.FindControl<DocumentAreaView>("DocumentArea")!;
            var editor = FindActiveEditor(window, target);
            await UiTestHost.WaitForAsync(() => GetFolds(editor).Length == 3);
            foreach (var fold in GetFolds(editor).Reverse())
            {
                fold.IsFolded = true;
            }
            await vm.OpenDocumentFromPathAsync(south, token);
            var origin = vm.SelectedDocument!;
            await vm.ParseDocumentCommand.ExecuteAsync(null);
            Assert.Single(origin.ParseIssues);
            vm.NewDocumentCommand.Execute(null);
            var draft = vm.SelectedDocument!;
            draft.Text = "Write-Output @";
            await vm.ParseDocumentCommand.ExecuteAsync(null);
            var draftIssue = Assert.Single(draft.ParseIssues);
            vm.SelectedDocument = origin;
            var originEditor = FindActiveEditor(window, origin);
            originEditor.CaretOffset = 5;
            Assert.True(area.FocusActiveEditor());

            Press(window, Key.M, PhysicalKey.M, RawInputModifiers.Control | RawInputModifiers.Shift);
            var problems = Assert.Single(window.OwnedWindows.OfType<WorkspaceProblemsWindow>());
            var query = problems.FindControl<TextBox>("ProblemsQuery")!;
            var list = problems.FindControl<ListBox>("ProblemsList")!;
            await UiTestHost.WaitForAsync(() => query.IsFocused && list.ItemCount == 3);
            var model = Assert.IsType<WorkspaceProblemsViewModel>(problems.DataContext);
            Assert.Equal(2, model.VisibleProblems.Count(row => row.FileName == "Probe.ps1"));
            Assert.Equal("Unsaved document", Assert.Single(model.VisibleProblems, row => ReferenceEquals(row.Issue, draftIssue)).FilePath);
            Assert.Contains(model.VisibleProblems, row => row.FolderLabel.EndsWith("North relay", StringComparison.Ordinal));
            Assert.Contains(model.VisibleProblems, row => row.FolderLabel.EndsWith("South relay", StringComparison.Ordinal));
            await UiTestHost.WaitForAsync(() => list.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Name == "ProblemMessage"));
            AssertAligned("ProblemLocation", "ProblemsLocationHeading");
            AssertAligned("ProblemMessage", "ProblemsMessageHeading");
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(problems, "workspace-problems-overview.png", shell.ContentRoot)));

            problems.KeyTextInput("North relay");
            await UiTestHost.WaitForAsync(() => list.ItemCount == 1);
            Assert.Equal(north, Assert.Single(model.VisibleProblems).FilePath);
            Press(problems, Key.Down, PhysicalKey.ArrowDown);
            Press(problems, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => !problems.IsVisible && ReferenceEquals(vm.SelectedDocument, target) &&
                ReferenceEquals(target.ActiveParseIssue, targetIssue) && area.ActiveEditorHasFocus());
            var result = FindActiveEditor(window, target);
            Assert.Equal(targetIssue.StartOffset, result.CaretOffset);
            var folded = Assert.Single(GetFolds(result), fold => fold.IsFolded);
            Assert.Equal(6, result.Document.GetLineByOffset(folded.StartOffset).LineNumber);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-problems-reveal-700.png", shell.ContentRoot)));

            vm.NavigateSourceBackCommand.Execute(null);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(vm.SelectedDocument, origin) && area.ActiveEditorHasFocus());
            Assert.Equal(5, FindActiveEditor(window, origin).CaretOffset);

            void AssertAligned(string cellName, string headerName)
            {
                var header = problems.FindControl<TextBlock>(headerName)!.TranslatePoint(default, problems)!.Value;
                var cell = list.GetVisualDescendants().OfType<TextBlock>().First(text => text.Name == cellName)
                    .TranslatePoint(default, problems)!.Value;
                Assert.InRange(Math.Abs(cell.X - header.X), 0, 1);
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task FolderScanUsesDraftsAndOpensVerifiedDiskIssuesWithoutLoadingModules()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-folder-problems-");
        try
        {
            var relay = root.CreateSubdirectory("Northern relay");
            var unopened = Path.Combine(relay.FullName, "Inspect-Sensor.ps1");
            var draftPath = Path.Combine(root.FullName, "Read-Thresholds.ps1");
            var stale = Path.Combine(root.FullName, "Stale.ps1");
            var manifest = Path.Combine(root.FullName, "RelaySettings.psd1");
            var marker = Path.Combine(root.FullName, "module-was-loaded.txt");
            const string source = """
                using module '../Sensors.psm1'
                #region Sensor read
                $sensorName = 'North-01'
                Write-Output @
                #endregion
                """;
            await File.WriteAllTextAsync(unopened, source, token);
            await File.WriteAllTextAsync(draftPath, "Write-Output @", token);
            await File.WriteAllTextAsync(stale, "Write-Output @", token);
            await File.WriteAllTextAsync(manifest, "@{ RootModule = 'Sensors.psm1'", token);
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "Sensors.psm1"),
                $"[IO.File]::WriteAllText('{marker.Replace("'", "''", StringComparison.Ordinal)}', 'loaded')", token);
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "Needs-module.ps1"),
                "using module './Sensors.psm1'\nWrite-Output @", token);
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "Continued-import.ps1"),
                "using `\nmodule './Sensors.psm1'\nWrite-Output @", token);
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "Computed-import.ps1"),
                "using module $Env:PSA_MODULE\nWrite-Output @", token);

            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            var window = shell.Window;
            vm.AutoParse = false;
            await vm.OpenFolderAsync(root.FullName, token);
            await vm.OpenDocumentFromPathAsync(draftPath, token);
            var draft = vm.SelectedDocument!;
            draft.Text = "# Local threshold changes\n\n$threshold = 40\nWrite-Output @";
            var origin = Assert.Single(vm.Documents, document => document != draft);
            vm.SelectedDocument = origin;
            FindActiveEditor(window, origin).CaretOffset = 5;
            var originalCount = vm.Documents.Count;
            Assert.Empty(draft.ParseIssues);

            Press(window, Key.M, PhysicalKey.M, RawInputModifiers.Control | RawInputModifiers.Shift);
            var problems = Assert.Single(window.OwnedWindows.OfType<WorkspaceProblemsWindow>());
            problems.Width = problems.MinWidth;
            problems.Height = problems.MinHeight;
            var model = Assert.IsType<WorkspaceProblemsViewModel>(problems.DataContext);
            var query = problems.FindControl<TextBox>("ProblemsQuery")!;
            var scan = problems.FindControl<Button>("ProblemsScanFolder")!;
            Assert.True(scan.Focus());
            Press(problems, Key.Space, PhysicalKey.Space);
            await UiTestHost.WaitForAsync(() => model.ScanStatus.StartsWith("Checked ", StringComparison.Ordinal));
            Assert.Contains("3 syntax-only (dependencies not resolved).", model.ScanStatus);
            Assert.Contains("1 skipped (parser context required).", model.ScanStatus);
            Assert.False(File.Exists(marker));
            Assert.Equal(originalCount, vm.Documents.Count);
            Assert.Same(origin, vm.SelectedDocument);
            Assert.Equal(5, FindActiveEditor(window, origin).CaretOffset);
            var issue = Assert.Single(model.VisibleProblems, row => row.FilePath == draftPath);
            Assert.Same(draft, issue.Document);
            Assert.Equal(4, issue.Issue.Line);
            Assert.Contains(model.VisibleProblems, row => row.FilePath == manifest);
            Assert.Contains(model.VisibleProblems, row => row.FilePath == unopened && row.Issue.Line == 4);
            Assert.Contains(model.VisibleProblems, row => row.FileName == "Needs-module.ps1" && row.Issue.Line == 2);
            Assert.Contains(model.VisibleProblems, row => row.FileName == "Continued-import.ps1" && row.Issue.Line == 3);
            Assert.DoesNotContain(model.VisibleProblems, row => row.FileName == "Computed-import.ps1");
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(problems, "workspace-diagnostics-folder-440.png", shell.ContentRoot)));
            problems.Width = 620;
            problems.Height = 360;
            await UiTestHost.WaitForAsync(() => problems.ClientSize.Width == 620 && problems.ClientSize.Height == 360);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(problems, "workspace-diagnostics-folder.png", shell.ContentRoot)));

            // Correct an unopened file after the scan. Retiring its row must not close the dialog or open the file.
            await File.WriteAllTextAsync(stale, "'now valid'", token);
            Assert.True(query.Focus());
            query.Text = "Stale.ps1";
            await UiTestHost.WaitForAsync(() => model.VisibleProblems.Count == 1);
            Press(problems, Key.Down, PhysicalKey.ArrowDown);
            Press(problems, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => model.ScanStatus.StartsWith("The source changed", StringComparison.Ordinal));
            Assert.True(problems.IsVisible);
            Assert.Equal(originalCount, vm.Documents.Count);
            Assert.Same(origin, vm.SelectedDocument);
            Assert.Empty(model.VisibleProblems);

            query.Text = "Northern relay";
            await UiTestHost.WaitForAsync(() => model.VisibleProblems.Count == 1);
            Press(problems, Key.Down, PhysicalKey.ArrowDown);
            Press(problems, Key.Enter, PhysicalKey.Enter);
            var area = window.FindControl<DocumentAreaView>("DocumentArea")!;
            await UiTestHost.WaitForAsync(() => !problems.IsVisible && vm.SelectedDocument?.SourcePath == unopened &&
                vm.SelectedDocument.ActiveParseIssue is not null && area.ActiveEditorHasFocus());
            var opened = vm.SelectedDocument!;
            Assert.Equal(source, opened.Text);
            Assert.False(opened.IsDirty);
            Assert.Equal(4, opened.ActiveParseIssue!.Line);
            Assert.Equal(opened.ActiveParseIssue.StartOffset, FindActiveEditor(window, opened).CaretOffset);
            Assert.Equal("Syntax only: 1 parse issue. Dependencies not resolved.", opened.ParseSummary);
            Assert.False(File.Exists(marker));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-dependency-diagnostic-jump.png", shell.ContentRoot)));
            Assert.Equal(source, await File.ReadAllTextAsync(unopened, token));
            vm.NavigateSourceBackCommand.Execute(null);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(vm.SelectedDocument, origin) && area.ActiveEditorHasFocus());
            Assert.Equal(5, FindActiveEditor(window, origin).CaretOffset);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RetiredFolderScanCannotPublishAfterCancellation(bool replaceFolder)
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-problem-scan-race-");
        var first = root.CreateSubdirectory("First").FullName;
        var second = root.CreateSubdirectory("Second").FullName;
        var parser = new GatedFolderParser();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(first, "Old.ps1"), "# wait for release\nWrite-Output @", token);
            await File.WriteAllTextAsync(Path.Combine(second, "New.ps1"), "Write-Output @", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
                services.AddSingleton<IScriptParseService>(parser));
            await shell.ViewModel.OpenFolderAsync(first, token);
            Press(shell.Window, Key.M, PhysicalKey.M, RawInputModifiers.Control | RawInputModifiers.Shift);
            var window = Assert.Single(shell.Window.OwnedWindows.OfType<WorkspaceProblemsWindow>());
            var model = Assert.IsType<WorkspaceProblemsViewModel>(window.DataContext);
            var firstScan = model.ScanOrCancelAsync();
            await parser.Entered.Task.WaitAsync(TimeSpan.FromSeconds(8), token);
            Assert.Equal("Cancel Scan", model.ScanButtonLabel);

            if (replaceFolder)
            {
                await shell.ViewModel.OpenFolderAsync(second, token);
            }
            else
            {
                await model.ScanOrCancelAsync();
                Assert.Equal("Folder scan canceled.", model.ScanStatus);
                File.Delete(Path.Combine(first, "Old.ps1"));
                await File.WriteAllTextAsync(Path.Combine(first, "New.ps1"), "Write-Output @", token);
            }
            Assert.Equal("Scan Folder", model.ScanButtonLabel);
            await model.ScanOrCancelAsync();
            Assert.Equal("New.ps1", Assert.Single(model.VisibleProblems).FileName);
            parser.Release.TrySetResult();
            await firstScan.WaitAsync(TimeSpan.FromSeconds(8), token);
            Assert.Equal("New.ps1", Assert.Single(model.VisibleProblems).FileName);
        }
        finally
        {
            parser.Release.TrySetResult();
            root.Delete(recursive: true);
        }
    }

    private sealed class GatedFolderParser : IScriptParseService
    {
        private readonly PowerShellScriptParseService _native = new();
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ScriptParseResult> ParseAsync(string scriptText, CancellationToken cancellationToken = default) =>
            _native.ParseAsync(scriptText, cancellationToken);
        public Task<ScriptDelimiterMatch?> FindDelimiterMatchAsync(string scriptText, int offset, CancellationToken cancellationToken = default) =>
            _native.FindDelimiterMatchAsync(scriptText, offset, cancellationToken);

        public async Task<ScriptParseResult?> ParseWorkspaceSourceAsync(string scriptText, CancellationToken cancellationToken = default)
        {
            if (scriptText.StartsWith("# wait for release", StringComparison.Ordinal))
            {
                Entered.TrySetResult();
                await Release.Task;
                // A stale response must be retired even when the underlying worker finishes after cancellation.
                return await _native.ParseWorkspaceSourceAsync(scriptText, CancellationToken.None);
            }
            return await _native.ParseWorkspaceSourceAsync(scriptText, cancellationToken);
        }
    }

    [AvaloniaFact]
    public async Task EscapeRetiresAnUnopenedFileReadEvenIfTheReaderReturnsLate()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-problem-jump-race-");
        var reader = new DelayedProblemSource();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "Verify-Sensor.ps1"), "Write-Output @", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
                services.AddSingleton<IWorkspaceTextSearch>(reader));
            await shell.ViewModel.OpenFolderAsync(root.FullName, token);
            var original = Assert.Single(shell.ViewModel.Documents);
            Press(shell.Window, Key.M, PhysicalKey.M, RawInputModifiers.Control | RawInputModifiers.Shift);
            var window = Assert.Single(shell.Window.OwnedWindows.OfType<WorkspaceProblemsWindow>());
            var model = Assert.IsType<WorkspaceProblemsViewModel>(window.DataContext);
            await model.ScanOrCancelAsync();
            var pending = model.NavigateAsync(Assert.Single(model.VisibleProblems));
            await reader.Entered.Task.WaitAsync(TimeSpan.FromSeconds(8), token);
            Press(window, Key.Escape, PhysicalKey.Escape);
            Assert.False(window.IsVisible);
            reader.Release.TrySetResult();
            Assert.Null(await pending.WaitAsync(TimeSpan.FromSeconds(8), token));
            Assert.Same(original, Assert.Single(shell.ViewModel.Documents));
            Assert.Same(original, shell.ViewModel.SelectedDocument);
            Assert.False(shell.ViewModel.NavigateSourceBackCommand.CanExecute(null));
        }
        finally
        {
            reader.Release.TrySetResult();
            root.Delete(recursive: true);
        }
    }

    private sealed class DelayedProblemSource : IWorkspaceTextSearch
    {
        private readonly WorkspaceTextSearch _inner = new();
        private int _reads;
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<WorkspaceTextSearchResults> FindAsync(string root, string query, bool matchCase,
            IReadOnlyList<WorkspaceTextBuffer> openBuffers, CancellationToken cancellationToken, WorkspaceSearchPathFilter? files = null, WorkspaceRegexOptions? regex = null) =>
            _inner.FindAsync(root, query, matchCase, openBuffers, cancellationToken, files);

        public async Task<string?> ReadSourceAsync(string root, string path, CancellationToken cancellationToken)
        {
            var source = await _inner.ReadSourceAsync(root, path, cancellationToken);
            if (Interlocked.Increment(ref _reads) == 2)
            {
                Entered.TrySetResult();
                await Release.Task;
            }
            return source;
        }
    }

    [AvaloniaFact]
    public async Task RetiredProblemsDoNotJumpAndEscapeRestoresEditorFocus()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        vm.AutoParse = false;
        var doc = Assert.Single(vm.Documents);
        doc.Text = "Write-Output @";
        await vm.ParseDocumentCommand.ExecuteAsync(null);
        var area = window.FindControl<DocumentAreaView>("DocumentArea")!;
        Assert.True(area.FocusActiveEditor());
        window.FindControl<MenuItem>("WorkspaceProblemsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var problems = Assert.Single(window.OwnedWindows.OfType<WorkspaceProblemsWindow>());
        var query = problems.FindControl<TextBox>("ProblemsQuery")!;
        var model = Assert.IsType<WorkspaceProblemsViewModel>(problems.DataContext);
        var initial = Assert.Single(model.VisibleProblems);
        doc.Text = "'valid draft'";
        Assert.False(model.Owns(initial));
        await UiTestHost.WaitForAsync(() => query.IsFocused && model.HasNoVisibleProblems);
        Assert.False(model.CanGoTo);
        Press(problems, Key.Enter, PhysicalKey.Enter);
        Assert.True(problems.IsVisible);
        Assert.False(vm.NavigateSourceBackCommand.CanExecute(null));

        doc.Text = "# adds a line\nWrite-Output @";
        await vm.ParseDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => model.VisibleProblems.Count == 1);
        Assert.Equal(2, Assert.Single(model.VisibleProblems).Issue.Line);
        problems.KeyTextInput("no matching text");
        await UiTestHost.WaitForAsync(() => model.HasNoVisibleProblems);
        Assert.Equal("No issues match this filter.", model.EmptyMessage);
        Press(problems, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !problems.IsVisible && area.ActiveEditorHasFocus());
        Assert.False(vm.NavigateSourceBackCommand.CanExecute(null));
    }

    private static TextEditor FindActiveEditor(Window window, DocumentTabViewModel tab)
    {
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        Assert.Same(tab, view.DataContext);
        return UiTestHost.FindRequiredDescendant<TextEditor>(view);
    }

    private static FoldingSection[] GetFolds(TextEditor editor) =>
        Assert.Single(editor.TextArea.LeftMargins.OfType<FoldingMargin>()).FoldingManager.AllFoldings.ToArray();

    private static void Press(TopLevel topLevel, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        topLevel.KeyPress(key, modifiers, physical, null);
        if (topLevel.IsVisible)
        {
            topLevel.KeyRelease(key, modifiers, physical, null);
        }
    }
}
