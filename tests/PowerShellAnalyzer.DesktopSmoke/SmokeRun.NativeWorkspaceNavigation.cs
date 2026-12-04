using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.ReleaseVerification;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyNativeWorkspaceNavigationAsync(MainWindow window, MainWindowViewModel owner,
        RunspaceTabViewModel runspace, string backend)
    {
        Stage("Return to a split editor's last keyboard edit from another tab");
        window.Width = 1320;
        window.Height = 710;
        window.SetSidebarPaneWidth(180);
        if (OperatingSystem.IsWindows()) await ActivateWindowsTargetAsync(window);
        else await X11WorkbenchInput.WaitForInputAsync(window);
        await WaitUntilAsync(() => !runspace.IsStartingProfile && !runspace.IsBusy);
        var execution = runspace.LatestExecutionRequestId;
        var root = Directory.CreateDirectory(Path.Combine(scratch, "Relay Surveys"));
        var surveys = root.CreateSubdirectory("Surveys");
        var path = Path.Combine(root.FullName, "Field notes.ps1");
        const string saved = "# Relay readiness\n$station = 'Harbor'\nGet-Date";
        const string insertion = " Pier";
        var editOffset = saved.IndexOf("Harbor", StringComparison.Ordinal) + "Harbor".Length;
        var draft = saved.Insert(editOffset, insertion);
        var lastEdit = editOffset + insertion.Length;
        await File.WriteAllTextAsync(path, saved);
        await owner.OpenFolderAsync(root.FullName);
        owner.AutoRefreshFileExplorer = false;
        owner.FollowActiveFileInExplorer = false;
        owner.AutoParse = false;
        await owner.OpenDocumentFromPathAsync(path);
        var edited = owner.SelectedDocument!;
        var area = window.FindControl<DocumentAreaView>("DocumentArea")!;
        Require(edited.SourcePath == path && area.SetEditorSplit(true, focusEditor: true), "Could not open the split fixture.");
        await WaitUntilAsync(() => Panes(edited) is [_, var secondary] && secondary.TextArea.IsFocused && secondary.Text == saved);
        var split = Panes(edited);
        split[1].CaretOffset = editOffset;
        if (OperatingSystem.IsWindows())
            NativeWindowsKeyboard.TypeText(ForegroundWindowsHandle(window), Environment.ProcessId, insertion);
        else
            await X11WorkbenchInput.TypeAsync(window, insertion);
        await WaitUntilAsync(() => edited.Text == draft && owner.NavigateToLastEditCommand.CanExecute(null));
        Require(split[0].TextArea.Focus(), "Could not set the primary split caret.");
        split[0].CaretOffset = 4;

        var cachedSurveys = owner.FileExplorerItems.Single(item => item.FullPath == surveys.FullName);
        Require(cachedSurveys.LoadState == FileExplorerLoadState.Empty, "The Explorer fixture must start with a cached empty directory.");
        var nested = surveys.CreateSubdirectory("North pier");
        var target = Path.Combine(nested.FullName, "Harbor [report].ps1");
        const string unopenedCommand = "throw 'This report must not run'";
        await File.WriteAllTextAsync(target, unopenedCommand);
        await owner.OpenDocumentFromPathAsync(target);
        var report = owner.SelectedDocument!;
        await WaitUntilAsync(() => report.SourcePath == target && Panes(report) is [var first, _] && first.Text == unopenedCommand);
        Require(Panes(report)[0].TextArea.Focus(), "Could not focus the other document before invoking Last Edit.");
        await SendAsync(Key.Back, KeyModifiers.Control | KeyModifiers.Shift);
        await WaitUntilAsync(() => ReferenceEquals(owner.SelectedDocument, edited) && Panes(edited) is [var primary, var secondary] &&
            primary.CaretOffset == 4 && secondary.CaretOffset == lastEdit && secondary.TextArea.IsFocused,
            () => $"Last edit did not restore the intended split. Active tab: {owner.SelectedDocument?.Title}; " +
                $"carets: {string.Join(", ", Panes(edited).Select(pane => pane.CaretOffset))}.");
        Require(edited.IsDirty && edited.Text == draft && await File.ReadAllTextAsync(path) == saved,
            "Last edit navigation changed the saved file or the draft.");
        await CaptureAsync(window, $"{backend}-last-edit-split.png");
        _report["WorkspaceLastEdit"] = new { LastEdit = lastEdit, PrimaryCaret = 4, OriginalTabAndSplit = true, SavedFileUnchanged = true };

        Stage("Reveal a newly created file through its inactive tab's keyboard menu");
        window.Width = 940;
        owner.IsFileExplorerVisible = false;
        var strip = FindByName<ScrollViewer>(window, "DocumentTabViewport");
        TabItem? inactive = null;
        await WaitUntilAsync(() => (inactive = strip.GetVisualDescendants().OfType<TabItem>().FirstOrDefault(tab =>
            tab.IsEffectivelyVisible && tab.Bounds.Width > 0 && ReferenceEquals(tab.DataContext, report))) is not null);
        Require(inactive!.Focus() && ReferenceEquals(owner.SelectedDocument, edited), "Focusing the tab header changed the active document.");
        await SendAsync(Key.F10, KeyModifiers.Shift);
        await WaitUntilAsync(() => inactive.ContextMenu is { IsOpen: true } menu && menu.Items.OfType<MenuItem>().Any(item =>
            Equals(item.Header, "Reveal in Explorer") && item.IsEnabled && item.Bounds.Height > 0));
        var menu = inactive.ContextMenu!;
        var actions = menu.Items.OfType<MenuItem>().ToArray();
        var reveal = actions.Single(item => Equals(item.Header, "Reveal in Explorer"));
        for (var step = 0; step < actions.Length && !reveal.IsSelected; step++)
        {
            var previous = actions.FirstOrDefault(item => item.IsSelected);
            await SendAsync(Key.Down);
            await WaitUntilAsync(() => !menu.IsOpen || actions.Any(item => item.IsSelected && !ReferenceEquals(item, previous)));
            Require(menu.IsOpen, "The tab menu closed before selecting Reveal in Explorer.");
        }
        Require(reveal.IsSelected, "The inactive tab's Reveal in Explorer was not selected.");
        await SendAsync(Key.Enter);
        await WaitUntilAsync(() => !menu.IsOpen && owner.IsFileExplorerVisible && owner.SelectedFileExplorerItem?.FullPath == target &&
            window.GetVisualDescendants().OfType<TreeViewItem>().Any(row => row.IsEffectivelyVisible && row.Bounds.Height > 0 &&
                ReferenceEquals(row.DataContext, owner.SelectedFileExplorerItem) && row.IsSelected),
            () => $"The new file was not selected in the visible Explorer: {owner.StatusText}");
        Require(cachedSurveys.IsExpanded && cachedSurveys.Children.Single().IsExpanded && ReferenceEquals(owner.SelectedDocument, edited) &&
            edited.IsDirty && edited.Text == draft && await File.ReadAllTextAsync(path) == saved && runspace.LatestExecutionRequestId == execution,
            "Reveal changed the active document, ran source, or failed to expand the exact new route.");
        await CaptureAsync(window, $"{backend}-reveal-inactive-tab.png");
        _report["WorkspaceTabReveal"] = new { File = Path.GetFileName(target), FreshRoute = true, VisibleSelection = true,
            ActiveDirtyDraftUnchanged = true, ExecutionUnchanged = true };

        TextEditor[] Panes(DocumentTabViewModel document) => area.GetVisualDescendants().OfType<DocumentEditorView>()
            .Where(view => view.IsEffectivelyVisible && ReferenceEquals(view.DataContext, document)).OrderBy(view => view.IsSecondaryPane)
            .Select(view => view.FindControl<TextEditor>("Editor")!).ToArray();

        Task SendAsync(Key key, KeyModifiers modifiers = KeyModifiers.None)
        {
            if (!OperatingSystem.IsWindows()) return X11WorkbenchInput.SendAsync(window, key, modifiers);
            SendWindowsKey(window, key, modifiers);
            return Task.CompletedTask;
        }
    }
}
