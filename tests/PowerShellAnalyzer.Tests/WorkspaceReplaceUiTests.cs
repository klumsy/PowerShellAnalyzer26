using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceReplaceUiTests
{
    [AvaloniaFact]
    public async Task RegexSearchHandsOffCaptureGroupsAndAppliesOnlyReviewedDraftEdits()
    {
        var root = Directory.CreateTempSubdirectory("psa-workspace-regex-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var path = Path.Combine(root.FullName, "Routes.ps1");
            var notes = Path.Combine(root.FullName, "Notes.md");
            const string original = "$routes = @('relay/east-042', 'relay/west-219')\r\n";
            const string draft = original + "# working copy: relay/north-501\n";
            const string updated = "$routes = @('east/042', 'west/219')\r\n# working copy: north/501\n";
            await File.WriteAllTextAsync(path, original, token);
            await File.WriteAllTextAsync(notes, original, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var owner = shell.Window;
            var vm = shell.ViewModel;
            await vm.OpenFolderAsync(root.FullName, token);
            await vm.OpenDocumentFromPathAsync(path, token);
            var tab = vm.SelectedDocument!;
            tab.Text = draft;

            owner.FindControl<MenuItem>("FindInFilesMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await UiTestHost.WaitForAsync(() => owner.OwnedWindows.OfType<WorkspaceTextSearchWindow>().Any());
            var search = Assert.Single(owner.OwnedWindows.OfType<WorkspaceTextSearchWindow>());
            var searchModel = Assert.IsType<WorkspaceTextSearchViewModel>(search.DataContext);
            var searchToggle = search.FindControl<CheckBox>("WorkspaceSearchRegex")!;
            await UiTestHost.WaitForAsync(() => searchToggle.Bounds.Width > 0);
            Click(search, searchToggle);
            Assert.True(searchModel.UseRegex);
            search.FindControl<TextBox>("WorkspaceSearchQuery")!.Text = "(";
            await ClickAsync(search, "WorkspaceSearchButton");
            await UiTestHost.WaitForAsync(() => searchModel.Status.Contains("Invalid regular expression", StringComparison.Ordinal));
            Assert.Empty(searchModel.Matches);
            const string query = @"relay/(?<zone>[a-z]+)-(\d{3})";
            search.FindControl<TextBox>("WorkspaceSearchQuery")!.Text = query;
            search.FindControl<TextBox>("WorkspaceSearchFiles")!.Text = "*.ps1";
            await ClickAsync(search, "WorkspaceSearchButton");
            await UiTestHost.WaitForAsync(() => searchModel.Matches.Count == 3);
            Assert.All(searchModel.Matches, match => Assert.True(match.FromDraft));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(search, "workspace-regex-find.png", shell.ContentRoot)));

            await ClickAsync(search, "WorkspaceSearchReplaceButton");
            await UiTestHost.WaitForAsync(() => owner.OwnedWindows.OfType<WorkspaceReplaceWindow>().Any());
            var review = Assert.Single(owner.OwnedWindows.OfType<WorkspaceReplaceWindow>());
            var model = Assert.IsType<WorkspaceReplaceViewModel>(review.DataContext);
            var replacement = review.FindControl<TextBox>("ReplaceNewTextInput")!;
            var replaceToggle = review.FindControl<CheckBox>("ReplaceRegex")!;
            Assert.True(replaceToggle.IsChecked);
            Assert.Equal(query, model.Query);
            Assert.Equal("*.ps1", model.FilePatterns);
            Assert.False(model.CanApply);
            replacement.Text = "${zone}/$1";

            await ClickAsync(review, "ReviewWorkspaceReplaceButton");
            await UiTestHost.WaitForAsync(() => model.CanApply);
            Click(review, replaceToggle);
            Assert.False(model.CanApply);
            Assert.Empty(model.Files);
            Click(review, replaceToggle);
            await ClickAsync(review, "ReviewWorkspaceReplaceButton");
            await UiTestHost.WaitForAsync(() => model.CanApply);
            var file = Assert.Single(model.Files);
            Assert.Equal(path, file.FullPath);
            Assert.Equal(3, file.Count);
            Assert.Equal(new[] { "$routes = @('east/042', 'west/219')", "# working copy: north/501" },
                file.Lines.Select(line => line.After));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(review, "workspace-regex-replace.png", shell.ContentRoot)));

            await ClickAsync(review, "ApplyWorkspaceReplaceButton");
            await UiTestHost.WaitForAsync(() => !review.IsVisible && vm.HasWorkspaceReplacementUndo);
            Assert.Equal(updated, tab.Text);
            Assert.Equal(original, await File.ReadAllTextAsync(path, token));
            Assert.Equal(original, await File.ReadAllTextAsync(notes, token));
            vm.UndoWorkspaceReplacement();
            Assert.Equal(draft, tab.Text);
            Assert.True(tab.IsDirty);
        }
        finally { root.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task FindHandoffRechecksScopeAndCaseAndOnlyEditsReviewedDrafts()
    {
        var root = Directory.CreateTempSubdirectory("psa-replace-scope-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var activeDir = root.CreateSubdirectory("services");
            var archiveDir = root.CreateSubdirectory("archive");
            var active = Path.Combine(activeDir.FullName, "Active.ps1");
            var next = Path.Combine(activeDir.FullName, "Worker.ps1");
            var excluded = Path.Combine(archiveDir.FullName, "Previous.ps1");
            var notes = Path.Combine(root.FullName, "Notes.md");
            const string initial = "# Relay / relay\r\n";
            foreach (var path in new[] { active, next, excluded, notes }) await File.WriteAllTextAsync(path, initial, token);
            await File.WriteAllTextAsync(Path.Combine(archiveDir.FullName, "Bulk.ps1"), string.Concat(Enumerable.Repeat(initial, 300)), token);

            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            var window = shell.Window;
            await vm.OpenFolderAsync(root.FullName, token);
            await vm.OpenDocumentFromPathAsync(excluded, token);
            var excludedDraft = vm.SelectedDocument!;
            excludedDraft.Text += "# do not touch Relay\n";
            await vm.OpenDocumentFromPathAsync(active, token);
            var activeDraft = vm.SelectedDocument!;
            const string draftText = "$service = 'Relay' # relay\r\n";
            activeDraft.Text = draftText;

            window.FindControl<MenuItem>("FindInFilesMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<WorkspaceTextSearchWindow>().Any());
            var search = Assert.Single(window.OwnedWindows.OfType<WorkspaceTextSearchWindow>());
            search.FindControl<TextBox>("WorkspaceSearchQuery")!.Text = "Relay";
            search.FindControl<CheckBox>("WorkspaceSearchMatchCase")!.IsChecked = true;
            const string scope = "*.ps1; !archive/**";
            search.FindControl<TextBox>("WorkspaceSearchFiles")!.Text = scope;
            await ClickAsync(search, "WorkspaceSearchButton");
            var results = search.FindControl<ListBox>("WorkspaceSearchResults")!;
            await UiTestHost.WaitForAsync(() => results.ItemCount == 2);

            await ClickAsync(search, "WorkspaceSearchReplaceButton");
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<WorkspaceReplaceWindow>().Any());
            var review = Assert.Single(window.OwnedWindows.OfType<WorkspaceReplaceWindow>());
            var model = Assert.IsType<WorkspaceReplaceViewModel>(review.DataContext);
            var replacement = review.FindControl<TextBox>("ReplaceNewTextInput")!;
            var filter = review.FindControl<TextBox>("ReplaceFilesInput")!;
            await UiTestHost.WaitForAsync(() => replacement.IsKeyboardFocusWithin);
            Assert.False(search.IsVisible);
            Assert.Equal("Relay", review.FindControl<TextBox>("ReplaceSearchInput")!.Text);
            Assert.Equal(scope, filter.Text);
            Assert.True(review.FindControl<CheckBox>("ReplaceMatchCase")!.IsChecked);
            Assert.Empty(model.Files);
            Assert.False(model.CanApply);
            Assert.False(vm.HasWorkspaceReplacementUndo);

            replacement.Text = "Station";
            await ClickAsync(review, "ReviewWorkspaceReplaceButton");
            await UiTestHost.WaitForAsync(() => model.CanApply && model.Files.Count == 2);
            Assert.All(model.Files, file => Assert.Equal(1, file.Count));
            Assert.Equal(new[] { active, next }, model.Files.Select(file => file.FullPath));

            filter.Text = "../outside/**";
            Assert.False(model.CanApply);
            Assert.False(model.CanReview);
            Assert.Empty(model.Files);
            await ClickAsync(review, "ReplaceClearFilesButton");
            Assert.True(filter.IsKeyboardFocusWithin);
            Assert.False(model.HasFilePatterns);
            Assert.True(model.CanReview);
            filter.Text = "services/Active.ps1";
            await ClickAsync(review, "ReviewWorkspaceReplaceButton");
            await UiTestHost.WaitForAsync(() => model.CanApply && model.Files.Count == 1);
            Assert.Equal(active, Assert.Single(model.Files).FullPath);
            Assert.Equal("1 change in 1 of 1 file", model.SelectionSummary);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(review, "workspace-replace-path-filter.png", shell.ContentRoot)));

            await ClickAsync(review, "ApplyWorkspaceReplaceButton");
            await UiTestHost.WaitForAsync(() => !review.IsVisible && vm.HasWorkspaceReplacementUndo);
            Assert.Equal("$service = 'Station' # relay\r\n", activeDraft.Text);
            Assert.Equal(initial + "# do not touch Relay\n", excludedDraft.Text);
            Assert.DoesNotContain(vm.Documents, document => document.SourcePath == next || document.SourcePath == notes);
            foreach (var path in new[] { active, next, excluded, notes }) Assert.Equal(initial, await File.ReadAllTextAsync(path, token));
            vm.UndoWorkspaceReplacement();
            Assert.Equal(draftText, activeDraft.Text);
            Assert.True(activeDraft.IsDirty);
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangingFileScopeOrRegexModeDiscardsAReviewThatCompletesAfterCancellation(bool changeMode)
    {
        var response = new TaskCompletionSource<WorkspaceReplacementReview>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken reviewToken = default;
        using var model = new WorkspaceReplaceViewModel(Path.GetTempPath(), (_, _, _, _, _, token) =>
        {
            reviewToken = token;
            return response.Task;
        }, (_, _) => throw new InvalidOperationException("Never apply a canceled review."), () => true);
        model.Query = "Relay";
        model.FilePatterns = "*.ps1";
        var pending = model.ReviewAsync();
        Assert.True(model.IsBusy);
        if (changeMode) model.UseRegex = true;
        else model.FilePatterns = "../not-in-workspace/**";
        var error = model.Status;
        Assert.True(reviewToken.IsCancellationRequested);
        response.SetResult(new([], "Stale review"));
        await pending;
        Assert.False(model.IsBusy);
        Assert.Equal(changeMode, model.CanReview);
        Assert.False(model.CanApply);
        Assert.Equal(error, model.Status);
    }

    [AvaloniaFact]
    public async Task ChangingFileScopeDuringApplyLeavesTheDraftsUnchangedEvenIfTheReadFinishes()
    {
        var root = Directory.CreateTempSubdirectory("psa-replace-scope-apply-");
        var token = TestContext.Current.CancellationToken;
        var source = new DelayNextReadSearch();
        const string original = "# Relay\r\n";
        try
        {
            var path = Path.Combine(root.FullName, "Target.ps1");
            await File.WriteAllTextAsync(path, original, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
                services.AddSingleton<IWorkspaceTextSearch>(source));
            var vm = shell.ViewModel;
            await vm.OpenFolderAsync(root.FullName, token);
            var review = await OpenAsync(shell.Window, "Relay", "Station");
            var model = Assert.IsType<WorkspaceReplaceViewModel>(review.DataContext);
            await UiTestHost.WaitForAsync(() => model.CanApply);
            Assert.Equal(path, Assert.Single(model.Files).FullPath);
            source.DelayNextRead = true;

            await ClickAsync(review, "ApplyWorkspaceReplaceButton");
            var readToken = await source.ReadRequested.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            var filter = review.FindControl<TextBox>("ReplaceFilesInput")!;
            Assert.True(filter.IsEffectivelyEnabled);
            filter.Text = "Other.ps1";
            Assert.True(readToken.IsCancellationRequested);
            source.FinishRead.SetResult(original);
            await UiTestHost.WaitForAsync(() => !model.IsBusy);
            Assert.True(review.IsVisible);
            Assert.Empty(model.Files);
            Assert.False(model.CanApply);
            Assert.False(vm.HasWorkspaceReplacementUndo);
            Assert.DoesNotContain(vm.Documents, document => document.SourcePath == path);
            Assert.Equal(original, await File.ReadAllTextAsync(path, token));
            await ClickAsync(review, "ReviewWorkspaceReplaceButton");
            await UiTestHost.WaitForAsync(() => !model.IsBusy && model.Status == "No changes to review.");
            review.Close();
        }
        finally
        {
            source.FinishRead.TrySetCanceled();
            root.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task ReviewAppliesOnlyCheckedFilesToDraftsAndUndoRestoresThePreviousDraft()
    {
        var root = Directory.CreateTempSubdirectory("psa-workspace-replace-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var draftPath = Path.Combine(root.FullName, "01-Draft.ps1");
            var newPath = Path.Combine(root.FullName, "02-Configuration.psd1");
            var ignoredPath = Path.Combine(root.FullName, "03-Excluded.ps1");
            const string diskDraft = "# original saved script\r\n";
            const string openDraft = "# unsaved\n$station = 'East Relay'\n";
            const string unopened = "@{\r\n    Label = 'West relay'; Parent = 'North relay'\r\n}\r\n";
            await File.WriteAllTextAsync(draftPath, diskDraft, token);
            await File.WriteAllTextAsync(newPath, unopened, token);
            await File.WriteAllTextAsync(ignoredPath, "'Keep this relay'", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var window = shell.Window;
            var vm = shell.ViewModel;
            await vm.OpenFolderAsync(root.FullName, token);
            await vm.OpenDocumentFromPathAsync(draftPath, token);
            var draft = vm.SelectedDocument!;
            draft.Text = openDraft;

            Assert.True(UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor").TextArea.Focus());
            var review = await OpenAsync(window, "relay", "station", shortcut: true);
            var model = Assert.IsType<WorkspaceReplaceViewModel>(review.DataContext);
            await UiTestHost.WaitForAsync(() => model.CanApply && model.Files.Count == 3);
            var excluded = Assert.Single(model.Files, file => file.FullPath == ignoredPath);
            var unopenedRow = Assert.Single(model.Files, file => file.FullPath == newPath);
            Assert.Equal(2, unopenedRow.Count);
            Assert.Contains("Parent = 'North station'", Assert.Single(unopenedRow.Lines).After, StringComparison.Ordinal);
            var list = review.FindControl<ListBox>("WorkspaceReplaceFiles")!;
            list.SelectedItem = unopenedRow;
            CheckBox? include = null;
            await UiTestHost.WaitForAsync(() => (include = list.GetVisualDescendants().OfType<CheckBox>()
                .FirstOrDefault(control => ReferenceEquals(control.DataContext, excluded))) is { Bounds.Width: > 0 });
            Click(review, include!);
            await UiTestHost.WaitForAsync(() => !excluded.Included);
            Assert.Equal("3 changes in 2 of 3 files", model.SelectionSummary);
            review.Width = review.MinWidth;
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(review, "workspace-replace-review.png", shell.ContentRoot)));

            await ClickAsync(review, "ApplyWorkspaceReplaceButton");
            await UiTestHost.WaitForAsync(() => !review.IsVisible && vm.HasWorkspaceReplacementUndo);
            var opened = Assert.Single(vm.Documents, document => document.SourcePath == newPath);
            Assert.Same(draft, vm.SelectedDocument);
            Assert.Equal(openDraft.Replace("Relay", "station", StringComparison.Ordinal), draft.Text);
            Assert.Equal(unopened.Replace("relay", "station", StringComparison.Ordinal), opened.Text);
            Assert.Equal(unopened, opened.LastSavedText);
            Assert.True(draft.IsDirty && opened.IsDirty);
            Assert.DoesNotContain(vm.Documents, document => document.SourcePath == ignoredPath);
            Assert.Equal(diskDraft, await File.ReadAllTextAsync(draftPath, token));
            Assert.Equal(unopened, await File.ReadAllTextAsync(newPath, token));
            Assert.Equal("'Keep this relay'", await File.ReadAllTextAsync(ignoredPath, token));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-replace-drafts.png", shell.ContentRoot)));

            var undo = window.FindControl<MenuItem>("UndoWorkspaceReplaceMenuItem")!;
            Assert.True(undo.IsEnabled);
            undo.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.False(vm.HasWorkspaceReplacementUndo);
            Assert.Equal(openDraft, draft.Text);
            Assert.True(draft.IsDirty);
            Assert.Equal(unopened, opened.Text);
            Assert.False(opened.IsDirty);
        }
        finally { root.Delete(recursive: true); }
    }

    [AvaloniaTheory]
    [InlineData("disk")]
    [InlineData("draft")]
    public async Task AStaleSelectedFileVetoesTheEntireBatch(string changed)
    {
        var root = Directory.CreateTempSubdirectory("psa-workspace-replace-stale-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var open = Path.Combine(root.FullName, "Open.ps1");
            var disk = Path.Combine(root.FullName, "Unopened.ps1");
            const string text = "'Relay'\n# keep exact\n";
            await File.WriteAllTextAsync(open, text, token);
            await File.WriteAllTextAsync(disk, text, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            await vm.OpenFolderAsync(root.FullName, token);
            await vm.OpenDocumentFromPathAsync(open, token);
            var original = vm.SelectedDocument!;
            var review = await OpenAsync(shell.Window, "Relay", "Station");
            var model = Assert.IsType<WorkspaceReplaceViewModel>(review.DataContext);
            await UiTestHost.WaitForAsync(() => model.CanApply && model.Files.Count == 2);
            var unrelatedEdit = text.Replace("keep exact", "updated", StringComparison.Ordinal);
            if (changed == "disk") await File.WriteAllTextAsync(disk, unrelatedEdit, token);
            else original.Text = unrelatedEdit;

            await ClickAsync(review, "ApplyWorkspaceReplaceButton");
            await UiTestHost.WaitForAsync(() => model.Status.Contains("nothing was edited", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(changed == "disk" ? text : unrelatedEdit, original.Text);
            Assert.Equal(changed == "disk" ? unrelatedEdit : text, await File.ReadAllTextAsync(disk, token));
            Assert.DoesNotContain(vm.Documents, document => document.SourcePath == disk);
            Assert.False(vm.HasWorkspaceReplacementUndo);
            review.Close();
        }
        finally { root.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task ASearchLimitDoesNotOfferToReplaceOnlyTheFirstPage()
    {
        var root = Directory.CreateTempSubdirectory("psa-workspace-replace-limit-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "many.ps1"), string.Concat(Enumerable.Repeat("'relay'\n", 251)), token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            await shell.ViewModel.OpenFolderAsync(root.FullName, token);
            var review = await OpenAsync(shell.Window, "relay", "");
            var model = Assert.IsType<WorkspaceReplaceViewModel>(review.DataContext);
            await UiTestHost.WaitForAsync(() => model.Status.Contains("Narrow the search", StringComparison.Ordinal));
            Assert.False(model.CanApply);
            Assert.Empty(model.Files);
            review.Close();
        }
        finally { root.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task UndoCannotDiscardLaterDraftEditsAndExplicitSaveWritesOnlyTheChosenTab()
    {
        var root = Directory.CreateTempSubdirectory("psa-workspace-replace-save-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var first = Path.Combine(root.FullName, "01.ps1");
            var second = Path.Combine(root.FullName, "02.ps1");
            const string original = "'relay'\r\n";
            const string changed = "'station'\r\n";
            await File.WriteAllTextAsync(first, original, token);
            await File.WriteAllTextAsync(second, original, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            await vm.OpenFolderAsync(root.FullName, token);
            var review = await OpenAsync(shell.Window, "relay", "station");
            await ClickAsync(review, "ApplyWorkspaceReplaceButton");
            await UiTestHost.WaitForAsync(() => !review.IsVisible && vm.HasWorkspaceReplacementUndo);
            var edited = Assert.Single(vm.Documents, document => document.SourcePath == first);
            var untouched = Assert.Single(vm.Documents, document => document.SourcePath == second);
            edited.Text += "# later draft\r\n";

            shell.Window.FindControl<MenuItem>("UndoWorkspaceReplaceMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Contains("Cannot undo", vm.StatusText, StringComparison.Ordinal);
            Assert.Equal(changed + "# later draft\r\n", edited.Text);
            Assert.Equal(changed, untouched.Text);
            vm.SelectedDocument = untouched;
            await vm.SaveSelectedDocumentAsync(token);
            Assert.Equal(changed, await File.ReadAllTextAsync(second, token));
            Assert.Equal(original, await File.ReadAllTextAsync(first, token));
            Assert.False(untouched.IsDirty);
            Assert.True(edited.IsDirty);
        }
        finally { root.Delete(recursive: true); }
    }

    private static async Task<WorkspaceReplaceWindow> OpenAsync(Window owner, string query, string replacement, bool shortcut = false)
    {
        if (shortcut) owner.KeyPress(Key.H, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.H, null);
        else owner.FindControl<MenuItem>("ReplaceInFilesMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UiTestHost.WaitForAsync(() => owner.OwnedWindows.OfType<WorkspaceReplaceWindow>().Any());
        var review = Assert.Single(owner.OwnedWindows.OfType<WorkspaceReplaceWindow>());
        review.FindControl<TextBox>("ReplaceSearchInput")!.Text = query;
        review.FindControl<TextBox>("ReplaceNewTextInput")!.Text = replacement;
        await ClickAsync(review, "ReviewWorkspaceReplaceButton");
        return review;
    }

    private static async Task ClickAsync(Window window, string name)
    {
        var button = window.FindControl<Button>(name)!;
        await UiTestHost.WaitForAsync(() => button.IsEffectivelyEnabled && button.Bounds.Width > 0);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        Click(window, button);
    }

    private static void Click(Window window, Control control)
    {
        var center = control.TranslatePoint(control.Bounds.Center - control.Bounds.Position, window)!.Value;
        window.MouseDown(center, MouseButton.Left);
        if (window.IsVisible) window.MouseUp(center, MouseButton.Left);
    }

    private sealed class DelayNextReadSearch : IWorkspaceTextSearch
    {
        private readonly WorkspaceTextSearch _search = new();
        public bool DelayNextRead { get; set; }
        public TaskCompletionSource<CancellationToken> ReadRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<string?> FinishRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<WorkspaceTextSearchResults> FindAsync(string root, string query, bool matchCase, IReadOnlyList<WorkspaceTextBuffer> openBuffers,
            CancellationToken cancellationToken, WorkspaceSearchPathFilter? files = null, WorkspaceRegexOptions? regex = null) =>
            _search.FindAsync(root, query, matchCase, openBuffers, cancellationToken, files, regex);

        public Task<string?> ReadSourceAsync(string root, string filePath, CancellationToken cancellationToken)
        {
            if (!DelayNextRead) return _search.ReadSourceAsync(root, filePath, cancellationToken);
            DelayNextRead = false;
            ReadRequested.SetResult(cancellationToken);
            return FinishRead.Task;
        }
    }
}
