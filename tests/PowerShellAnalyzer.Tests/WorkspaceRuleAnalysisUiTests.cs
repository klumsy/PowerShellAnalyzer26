using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceRuleAnalysisUiTests
{
    [AvaloniaFact]
    public async Task FolderAnalysisUsesUnsavedDraftsAndNavigatesOnlyVerifiedFindings()
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("psa-rule-analysis-ui-");
        try
        {
            var draftPath = Path.Combine(folder.FullName, "Unsaved-Relay.ps1");
            var diskPath = Path.Combine(folder.FullName, "Read-Relay.ps1");
            var stalePath = Path.Combine(folder.FullName, "Stale-Relay.ps1");
            await File.WriteAllTextAsync(draftPath, "Get-ChildItem", token);
            await File.WriteAllTextAsync(diskPath, "# Opening relay inventory\ngci", token);
            await File.WriteAllTextAsync(stalePath, "# Older source\ngci", token);
            await using var shell = await LaunchAsync();
            var window = shell.Window;
            var owner = shell.ViewModel;
            owner.AutoParse = false;
            var previous = owner.SelectedDocument!;
            previous.Text = "Write-Output @";
            await owner.ParseDocumentCommand.ExecuteAsync(null);
            Assert.Single(previous.ParseIssues);
            await owner.OpenFolderAsync(folder.FullName, token);
            await owner.OpenDocumentFromPathAsync(draftPath, token);
            var draft = owner.SelectedDocument!;
            draft.Text = "# Unsaved relay check\ngci";
            var runspace = owner.SelectedRunspace!;
            await UiTestHost.WaitForAsync(() => runspace.ConsoleTranscript.StartsWith("PSA26>", StringComparison.Ordinal));
            var transcript = runspace.ConsoleTranscript;

            var dialog = OpenProblems(window);
            var vm = Assert.IsType<WorkspaceProblemsViewModel>(dialog.DataContext);
            var query = dialog.FindControl<TextBox>("ProblemsQuery")!;
            await UiTestHost.WaitForAsync(() => query.IsFocused);
            await AnalyzeAsync(dialog, vm, "Analyze Folder");
            Assert.Equal(3, vm.VisibleProblems.Count(row => row.IsRule));
            Assert.Contains(vm.VisibleProblems, row => !row.IsRule);
            Assert.Same(draft, Assert.Single(vm.VisibleProblems, row => row.FilePath == draftPath).Document);
            Assert.Equal(transcript, runspace.ConsoleTranscript);
            await UiTestHost.CaptureAsync(dialog, "workspace-scriptanalyzer-rules.png", shell.ContentRoot);

            draft.Text = "# replaced since analysis";
            Assert.DoesNotContain(vm.VisibleProblems, row => row.FilePath == draftPath);
            await File.WriteAllTextAsync(stalePath, "Get-ChildItem", token);
            query.Text = "Stale-Relay PSAvoidUsingCmdletAliases";
            var stale = Assert.Single(vm.VisibleProblems);
            Assert.Null(await vm.NavigateAsync(stale));
            Assert.DoesNotContain(owner.Documents, document => document.SourcePath == stalePath);

            Assert.True(query.Focus());
            query.Text = "Read-Relay Warning";
            var target = Assert.Single(vm.VisibleProblems);
            Assert.Equal("Warning  /  PSAvoidUsingCmdletAliases", target.Kind);
            dialog.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            var area = window.FindControl<DocumentAreaView>("DocumentArea")!;
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && owner.SelectedDocument?.SourcePath == diskPath &&
                area.ActiveEditorHasFocus());
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(area);
            Assert.Equal("gci", editor.SelectedText);
            Assert.Empty(owner.SelectedDocument!.ParseIssues);
            Assert.Single(previous.ParseIssues);
            Assert.Equal(transcript, runspace.ConsoleTranscript);
        }
        finally { folder.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task ReviewFixRejectsAChangedDraftAndAcceptedFixIsOneUndoableEdit()
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("psa-rule-fix-ui-");
        try
        {
            var path = Path.Combine(folder.FullName, "Read-Relay.ps1");
            const string disk = "# On disk\nGet-ChildItem";
            const string original = "# Current unsaved relay check\ngci";
            await File.WriteAllTextAsync(path, disk, token);
            await using var shell = await LaunchAsync();
            var owner = shell.ViewModel;
            var main = shell.Window;
            owner.AutoParse = false;
            await owner.OpenDocumentFromPathAsync(path, token);
            var draft = owner.SelectedDocument!;
            draft.Text = original;
            var problems = OpenProblems(main);
            var model = Assert.IsType<WorkspaceProblemsViewModel>(problems.DataContext);
            var reviewButton = problems.FindControl<Button>("ProblemsReviewFix")!;

            var review = await OpenReviewAsync();
            Assert.Equal("gci", review.FindControl<TextBox>("CorrectionBefore")!.Text);
            Assert.Equal("Get-ChildItem", review.FindControl<TextBox>("CorrectionAfter")!.Text);
            draft.Text = "# A newer edit\ngci";
            Click(review, review.FindControl<Button>("ApplyCorrection")!);
            await UiTestHost.WaitForAsync(() => !review.IsVisible && !reviewButton.IsVisible);
            Assert.True(problems.IsVisible);
            Assert.Equal("# A newer edit\ngci", draft.Text);

            draft.Text = original;
            review = await OpenReviewAsync();
            await UiTestHost.CaptureAsync(review, "workspace-scriptanalyzer-review-fix.png", shell.ContentRoot);
            Click(review, review.FindControl<Button>("ApplyCorrection")!);
            var area = main.FindControl<DocumentAreaView>("DocumentArea")!;
            await UiTestHost.WaitForAsync(() => !problems.IsVisible && draft.Text == original.Replace("gci", "Get-ChildItem") &&
                area.ActiveEditorHasFocus());
            Assert.Equal(disk, await File.ReadAllTextAsync(path, token));
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(area);
            Assert.Equal("Get-ChildItem", editor.SelectedText);
            main.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null);
            await UiTestHost.WaitForAsync(() => draft.Text == original);

            async Task<RuleCorrectionWindow> OpenReviewAsync()
            {
                await AnalyzeAsync(problems, model, "Analyze Open Tabs");
                model.Selected = Assert.Single(model.VisibleProblems, row => row.FilePath == path);
                await UiTestHost.WaitForAsync(() => reviewButton.IsEffectivelyVisible && model.CanReviewCorrection);
                Click(problems, reviewButton);
                await UiTestHost.WaitForAsync(() => problems.OwnedWindows.OfType<RuleCorrectionWindow>().Any(review => review.IsVisible));
                return Assert.Single(problems.OwnedWindows.OfType<RuleCorrectionWindow>());
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task CancelAnalysisRejectsLateResultsAndDoesNotClearSyntaxErrors()
    {
        var gate = new GatedRuleAnalyzer();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceRuleAnalyzer>(gate));
        var owner = shell.ViewModel;
        owner.AutoParse = false;
        var document = owner.SelectedDocument!;
        document.Text = "Write-Output @";
        await owner.ParseDocumentCommand.ExecuteAsync(null);
        var issue = Assert.Single(document.ParseIssues);
        var dialog = OpenProblems(shell.Window);
        var vm = Assert.IsType<WorkspaceProblemsViewModel>(dialog.DataContext);
        try
        {
            await ChooseAnalysisMenuAsync(dialog, "Analyze Open Tabs");
            await UiTestHost.WaitForAsync(() => gate.Started.Task.IsCompleted && vm.CanCancelAnalysis);
            await ChooseAnalysisMenuAsync(dialog, "Cancel Analysis");
            await UiTestHost.WaitForAsync(() => gate.Cancellation.IsCancellationRequested && !vm.CanCancelAnalysis);
            gate.Release.TrySetResult();
            await UiTestHost.WaitForAsync(() => gate.Completion.IsCompleted);
            Assert.Equal("Rule analysis canceled.", vm.ScanStatus);
            Assert.Same(issue, Assert.Single(vm.VisibleProblems).Issue);
            Assert.True(dialog.IsVisible);
        }
        finally { gate.Release.TrySetResult(); }
    }

    private static Task<UiShellHandle> LaunchAsync() => UiTestHost.LaunchMainWindowAsync(configureServices: services =>
    {
        if (Environment.GetEnvironmentVariable("PSA_TEST_SCRIPTANALYZER") != "1")
            services.AddSingleton<IWorkspaceRuleAnalyzer, FixtureRuleAnalyzer>();
    });

    private static WorkspaceProblemsWindow OpenProblems(MainWindow main)
    {
        main.KeyPress(Key.M, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.M, null);
        return Assert.Single(main.OwnedWindows.OfType<WorkspaceProblemsWindow>());
    }

    private static async Task AnalyzeAsync(WorkspaceProblemsWindow dialog, WorkspaceProblemsViewModel vm, string action)
    {
        await ChooseAnalysisMenuAsync(dialog, action);
        await UiTestHost.WaitForAsync(() => vm.ScanStatus.StartsWith("Analyzed ", StringComparison.Ordinal));
    }

    private static async Task ChooseAnalysisMenuAsync(WorkspaceProblemsWindow dialog, string action)
    {
        var analyze = dialog.FindControl<Button>("ProblemsAnalyze")!;
        Click(dialog, analyze);
        var menu = Assert.IsType<MenuFlyout>(analyze.Flyout);
        var choice = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, action));
        await UiTestHost.WaitForAsync(() => menu.IsOpen && choice.IsEffectivelyEnabled && choice.Bounds.Width > 0);
        Click(TopLevel.GetTopLevel(choice)!, choice);
    }

    private static void Click(TopLevel root, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
    }

    private sealed class FixtureRuleAnalyzer : IWorkspaceRuleAnalyzer
    {
        public Task<WorkspaceDiagnosticScan> AnalyzeAsync(WorkspaceSources sources, CancellationToken token)
        {
            var reports = sources.Entries.Where(source => source.Text.EndsWith("\ngci", StringComparison.Ordinal))
                .Select(source => new WorkspaceDiagnosticReport(source, new ScriptParseResult(
                    [new ParseIssue("Use Get-ChildItem instead of the gci alias in scripts.", 2, 1, "gci", source.Text.Length - 3, source.Text.Length)
                    {
                        RuleId = "PSAvoidUsingCmdletAliases",
                        RuleSeverity = "Warning",
                        Correction = new(source.Text.Length - 3, "gci", "Get-ChildItem", "Replace gci with Get-ChildItem")
                    }], [], false))).ToArray();
            return Task.FromResult(new WorkspaceDiagnosticScan(reports, sources.Entries.Count, 0, 0, false));
        }
    }

    private sealed class GatedRuleAnalyzer : IWorkspaceRuleAnalyzer
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task Completion { get; private set; } = Task.CompletedTask;
        internal CancellationToken Cancellation { get; private set; }

        public Task<WorkspaceDiagnosticScan> AnalyzeAsync(WorkspaceSources sources, CancellationToken token)
        {
            Cancellation = token;
            var work = FinishAsync(sources);
            Completion = work;
            Started.SetResult();
            return work;
        }

        private async Task<WorkspaceDiagnosticScan> FinishAsync(WorkspaceSources sources)
        {
            await Release.Task;
            var source = Assert.Single(sources.Entries);
            return new([new(source, new ScriptParseResult([new ParseIssue("Late rule result", 1, 1, "W", 0, 1)
                { RuleId = "PSFixture", RuleSeverity = "Warning" }], [], false))], 1, 0, 0, false);
        }
    }
}
