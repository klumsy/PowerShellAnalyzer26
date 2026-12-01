using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Folding;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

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
