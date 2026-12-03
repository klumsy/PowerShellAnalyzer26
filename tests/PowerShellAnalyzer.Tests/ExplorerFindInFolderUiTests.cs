using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerFindInFolderUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DirectoryMenuFindsOnlyDescendantsAndPreviewsTheExactMatch(bool pointer)
    {
        if (!WorkspaceTextSearchTests.HasAnchoredFolderSearch) return;

        var token = TestContext.Current.CancellationToken;
        using var files = new Folders();
        var draftPath = files.Write("scripts/target/match.ps1", "# on disk");
        var nested = files.Write("scripts/target/nested/match.ps1", "# header\r\n# disk needle");
        files.Write("scripts/target/nested/ignored.ps1", "# excluded needle");
        var sibling = files.Write("scripts/target-neighbor/match.ps1", "# sibling needle");
        files.Write("scripts/match.ps1", "# parent needle");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var host = shell.Window;
        host.Width = host.MinWidth;
        host.Height = host.MinHeight;
        host.SetSidebarPaneWidth(180);
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(draftPath, token);
        var draft = vm.SelectedDocument!;
        draft.Text = "# dirty only needle";
        await vm.OpenDocumentFromPathAsync(sibling, token);
        var selectedBeforeSearch = vm.SelectedDocument!;
        selectedBeforeSearch.Text = "# sibling buffer needle";

        var scripts = Assert.Single(vm.FileExplorerItems);
        await vm.ActivateFileExplorerItemAsync(scripts);
        var folder = Path.GetDirectoryName(draftPath)!;
        var row = await WaitForRowAsync(host, folder);
        Assert.False(Assert.IsType<FileExplorerItemViewModel>(row.DataContext).IsExpanded);
        var search = await OpenFolderSearchAsync(host, row, pointer);
        Assert.Equal(folder, Assert.IsType<WorkspaceTextSearchViewModel>(search.DataContext).ScopePath);
        Assert.False(search.FindControl<Button>("WorkspaceSearchReplaceButton")!.IsVisible);
        var list = Results(search);
        UiTestHost.FindRequiredDescendant<TextBox>(search, "WorkspaceSearchFiles").Text = "*.ps1; !nested/ignored.ps1";
        Submit(search, "needle");
        await UiTestHost.WaitForAsync(() => list.ItemCount == 2 && list.SelectedIndex == 0);
        Assert.Collection(list.Items.Cast<WorkspaceTextMatch>(),
            match => Assert.Equal((draftPath, "match.ps1", "# dirty only needle", true),
                (match.FullPath, match.RelativePath, match.SourceLine, match.FromDraft)),
            match => Assert.Equal((nested, "nested/match.ps1", "# disk needle", false),
                (match.FullPath, match.RelativePath, match.SourceLine, match.FromDraft)));
        Assert.False(Assert.IsType<FileExplorerItemViewModel>(row.DataContext).IsExpanded);
        if (pointer)
        {
            Click(UiTestHost.FindRequiredDescendant<Button>(search, "WorkspaceSearchOpenButton"), MouseButton.Left);
        }
        else
        {
            Press(search, Key.Down, PhysicalKey.ArrowDown);
            Press(search, Key.Enter, PhysicalKey.Enter);
        }

        var expected = pointer ? "# dirty only needle" : "# header\r\n# disk needle";
        await WaitForPreviewAsync(search, expected, "needle");
        var capture = await UiTestHost.CaptureAsync(search,
            pointer ? "explorer-find-in-folder-preview-pointer-700.png" : "explorer-find-in-folder-preview-keyboard-700.png", shell.ContentRoot);
        Assert.True(File.Exists(capture));
        Assert.Same(selectedBeforeSearch, vm.SelectedDocument);
        Assert.DoesNotContain(vm.Documents, document => document.SourcePath == nested);
        Assert.Same(draft, vm.Documents.Single(document => document.SourcePath == draftPath));
        Assert.Equal("# on disk", await File.ReadAllTextAsync(draftPath, token));
    }

    [AvaloniaFact]
    public async Task EscapeAndWorkspaceSwitchCancelFolderSearchAndDropLateResults()
    {
        var token = TestContext.Current.CancellationToken;
        using var files = new Folders();
        using var replacement = new Folders();
        var file = files.Write("target/match.ps1", "# needle");
        var folder = Path.GetDirectoryName(file)!;
        var service = new GatedSearch(file);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceTextSearch>(service));
        var host = shell.Window;
        var vm = shell.ViewModel;
        var original = vm.SelectedDocument;
        await vm.OpenFolderAsync(files.Root, token);
        var row = await WaitForRowAsync(host, folder);
        var first = await OpenFolderSearchAsync(host, row);
        Submit(first, "needle");
        var canceled = Assert.Single(service.Scans);
        Assert.Equal((files.Root, folder), (canceled.Root, canceled.Folder));
        Press(first, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !first.IsVisible && canceled.Token.IsCancellationRequested && row.IsFocused);

        var second = await OpenFolderSearchAsync(host, row);
        Submit(second, "needle");
        var retired = service.Scans[1];
        await vm.OpenFolderAsync(replacement.Root, token);
        await UiTestHost.WaitForAsync(() => !second.IsVisible && retired.Token.IsCancellationRequested);
        canceled.Complete();
        retired.Complete();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Empty(service.Reads);
        Assert.Same(original, Assert.Single(vm.Documents));
        Assert.DoesNotContain(host.OwnedWindows, window => window.IsVisible && window.Title == "Find in Folder");
        Assert.Empty(Assert.IsType<WorkspaceTextSearchViewModel>(second.DataContext).Matches);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingMatchReadCannotSelectAfterFolderRowReplacementOrWorkspaceSwitch(bool swapWorkspace)
    {
        var token = TestContext.Current.CancellationToken;
        using var files = new Folders();
        using var replacement = new Folders();
        var file = files.Write("target/match.ps1", "# needle");
        var folder = Path.GetDirectoryName(file)!;
        var service = new GatedSearch(file);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceTextSearch>(service));
        var host = shell.Window;
        var vm = shell.ViewModel;
        var original = vm.SelectedDocument;
        await vm.OpenFolderAsync(files.Root, token);
        var originalItem = Assert.Single(vm.FileExplorerItems);
        var search = await OpenFolderSearchAsync(host, await WaitForRowAsync(host, folder));
        Submit(search, "needle");
        Assert.Single(service.Scans).Complete();
        await UiTestHost.WaitForAsync(() => Results(search).ItemCount == 1);
        Press(search, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => service.Reads.Count == 1);
        var read = Assert.Single(service.Reads);
        Assert.Equal((files.Root, file), (read.Root, read.Path));

        if (swapWorkspace)
        {
            await vm.OpenFolderAsync(replacement.Root, token);
        }
        else
        {
            Directory.Delete(folder, recursive: true);
            await vm.RefreshFileExplorerCommand.ExecuteAsync(null);
            Assert.Empty(vm.FileExplorerItems);
            files.Write("target/match.ps1", "# needle");
            await vm.RefreshFileExplorerCommand.ExecuteAsync(null);
            Assert.NotSame(originalItem, Assert.Single(vm.FileExplorerItems));
        }

        await UiTestHost.WaitForAsync(() => !search.IsVisible && read.Token.IsCancellationRequested);
        read.Completion.SetResult("# needle");
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Same(original, Assert.Single(vm.Documents));
        Assert.Same(original, vm.SelectedDocument);
    }

    [AvaloniaFact]
    public async Task OpenBufferCannotBypassPathValidationWhenItsFileBecomesALink()
    {
        if (!WorkspaceTextSearchTests.HasAnchoredFolderSearch || OperatingSystem.IsWindows()) return;

        var token = TestContext.Current.CancellationToken;
        using var files = new Folders();
        using var outside = new Folders();
        var file = files.Write("target/match.ps1", "# disk");
        var external = outside.Write("match.ps1", "# needle");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var original = vm.SelectedDocument;
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(file, token);
        vm.SelectedDocument!.Text = "# needle";
        vm.SelectedDocument = original;

        var host = shell.Window;
        var search = await OpenFolderSearchAsync(host, await WaitForRowAsync(host, Path.GetDirectoryName(file)!));
        Submit(search, "needle");
        await UiTestHost.WaitForAsync(() => Results(search).SelectedItem is WorkspaceTextMatch { FromDraft: true });
        File.Delete(file);
        File.CreateSymbolicLink(file, external);
        Press(search, Key.Enter, PhysicalKey.Enter);
        await WaitForStatusAsync(search, "That line changed");
        Assert.True(search.IsVisible);
        Assert.Same(original, vm.SelectedDocument);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IntermediateAliasRetargetCannotReadOrOpenTheOtherWorkspace(bool pivotAfterResults)
    {
        if (!WorkspaceTextSearchTests.HasAnchoredFolderSearch || OperatingSystem.IsWindows()) return;

        var token = TestContext.Current.CancellationToken;
        using var files = new Folders();
        files.Write("A/work/target/match.ps1", "# needle\n# belongs to A");
        files.Write("B/work/target/match.ps1", "# needle\n# belongs to B");
        var alias = Path.Combine(files.Root, "alias");
        Directory.CreateSymbolicLink(alias, Path.Combine(files.Root, "A"));
        var logicalWorkspace = Path.Combine(alias, "work");
        var logicalFolder = Path.Combine(logicalWorkspace, "target");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var original = vm.SelectedDocument;
        await vm.OpenFolderAsync(logicalWorkspace, token);
        var host = shell.Window;
        var search = await OpenFolderSearchAsync(host, await WaitForRowAsync(host, logicalFolder));
        if (pivotAfterResults)
        {
            Submit(search, "needle");
            await UiTestHost.WaitForAsync(() => Results(search).ItemCount == 1);
        }

        File.Delete(alias);
        Directory.CreateSymbolicLink(alias, Path.Combine(files.Root, "B"));
        Assert.Equal("# needle\n# belongs to B", await File.ReadAllTextAsync(Path.Combine(logicalFolder, "match.ps1"), token));
        if (pivotAfterResults)
        {
            Press(search, Key.Enter, PhysicalKey.Enter);
            await WaitForStatusAsync(search, "Could not preview the match.");
        }
        else
        {
            Submit(search, "needle");
            await WaitForStatusAsync(search, "Could not search the folder.");
            Assert.Empty(Results(search).Items);
        }
        Assert.Contains("no longer identifies the opened folder",
            UiTestHost.FindRequiredDescendant<TextBlock>(search, "WorkspaceSearchStatus").Text);
        Assert.True(search.IsVisible);
        Assert.Same(original, Assert.Single(vm.Documents));
        Assert.Same(original, vm.SelectedDocument);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AliasedWorkspacePreviewsOnlyVerifiedDiskBytesAndNeverCreatesOrReusesATab(bool alreadyOpen)
    {
        if (!WorkspaceTextSearchTests.HasAnchoredFolderSearch || OperatingSystem.IsWindows()) return;

        var token = TestContext.Current.CancellationToken;
        using var files = new Folders();
        var canonical = files.Write("A/work/target/match.ps1", "# needle\n# belongs to A");
        files.Write("B/work/target/match.ps1", "# needle\n# belongs to B");
        var alias = Path.Combine(files.Root, "alias");
        Directory.CreateSymbolicLink(alias, Path.Combine(files.Root, "A"));
        var logicalWorkspace = Path.Combine(alias, "work");
        var logicalFolder = Path.Combine(logicalWorkspace, "target");
        var logicalFile = Path.Combine(logicalFolder, "match.ps1");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var original = vm.SelectedDocument;
        await vm.OpenFolderAsync(logicalWorkspace, token);
        if (alreadyOpen)
        {
            await vm.OpenDocumentFromPathAsync(logicalFile, token);
            vm.SelectedDocument!.Text = "# needle\n# alias-bound draft";
            vm.SelectedDocument = original;
        }

        var search = await OpenFolderSearchAsync(shell.Window, await WaitForRowAsync(shell.Window, logicalFolder));
        Submit(search, "needle");
        await UiTestHost.WaitForAsync(() => Results(search).SelectedItem is WorkspaceTextMatch { FromOpenBuffer: false });
        Press(search, Key.Enter, PhysicalKey.Enter);
        await WaitForPreviewAsync(search, "# needle\n# belongs to A", "needle");
        Assert.Same(original, vm.SelectedDocument);
        Assert.Equal(alreadyOpen ? 2 : 1, vm.Documents.Count);
        Assert.DoesNotContain(vm.Documents, document => document.SourcePath == canonical);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStaleCleanTabCannotTakeAnOtherwiseIdenticalMatchLine(bool changeAfterResults)
    {
        if (!WorkspaceTextSearchTests.HasAnchoredFolderSearch) return;

        var token = TestContext.Current.CancellationToken;
        using var files = new Folders();
        var file = files.Write("target/match.ps1", "# needle\n# originally loaded");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var original = vm.SelectedDocument;
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(file, token);
        var clean = vm.SelectedDocument!;
        Assert.False(clean.IsDirty);
        vm.SelectedDocument = original;
        if (!changeAfterResults) files.Write("target/match.ps1", "# needle\n# external edit");
        var search = await OpenFolderSearchAsync(shell.Window, await WaitForRowAsync(shell.Window, Path.GetDirectoryName(file)!));
        Submit(search, "needle");
        await UiTestHost.WaitForAsync(() => Results(search).SelectedItem is WorkspaceTextMatch);
        Assert.Equal(changeAfterResults, Assert.IsType<WorkspaceTextMatch>(Results(search).SelectedItem).FromOpenBuffer);
        if (changeAfterResults) files.Write("target/match.ps1", "# needle\n# external edit");
        Press(search, Key.Enter, PhysicalKey.Enter);
        if (changeAfterResults)
            await WaitForStatusAsync(search, "That line changed");
        else
            await WaitForPreviewAsync(search, "# needle\n# external edit", "needle");
        Assert.True(search.IsVisible);
        Assert.Same(original, vm.SelectedDocument);
        Assert.Equal(2, vm.Documents.Count);
        Assert.Equal("# needle\n# originally loaded", clean.Text);
        Assert.False(clean.IsDirty);
    }

    [AvaloniaFact]
    public async Task QueryEditCancelsPendingNavigationAndNextOpenWinsWithoutWaitingForOldRead()
    {
        var token = TestContext.Current.CancellationToken;
        using var files = new Folders();
        var file = files.Write("target/match.ps1", "# old");
        var service = new GatedSearch(file);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceTextSearch>(service));
        var vm = shell.ViewModel;
        var original = vm.SelectedDocument;
        await vm.OpenFolderAsync(files.Root, token);
        var search = await OpenFolderSearchAsync(shell.Window, await WaitForRowAsync(shell.Window, Path.GetDirectoryName(file)!));
        Submit(search, "old");
        Assert.Single(service.Scans).Complete();
        await UiTestHost.WaitForAsync(() => Results(search).ItemCount == 1);
        Press(search, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => service.Reads.Count == 1);
        var old = Assert.Single(service.Reads);

        UiTestHost.FindRequiredDescendant<TextBox>(search, "WorkspaceSearchQuery").SelectAll();
        Submit(search, "new");
        Assert.True(old.Token.IsCancellationRequested);
        Assert.False(old.Completion.Task.IsCompleted);
        var newScan = Assert.Single(service.Scans, scan => scan.Query == "new");
        newScan.Complete();
        await UiTestHost.WaitForAsync(() => Results(search).SelectedItem is WorkspaceTextMatch { MatchedText: "new" });
        Press(search, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => service.Reads.Count == 2);

        old.Completion.SetResult("# old");
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.True(search.IsVisible);
        Assert.Same(original, Assert.Single(vm.Documents));
        Assert.False(UiTestHost.FindRequiredDescendant<Button>(search, "WorkspaceSearchOpenButton").IsEnabled);
        service.Reads[1].Completion.SetResult("# new");
        await WaitForPreviewAsync(search, "# new", "new");
        Assert.Same(original, Assert.Single(vm.Documents));
        Assert.Same(original, vm.SelectedDocument);
    }

    [AvaloniaFact]
    public async Task CaseOnlyRenameUsesOneVerifiedDirtyBufferAndNeverCreatesADuplicateTab()
    {
        if (!OperatingSystem.IsMacOS() || !WorkspaceTextSearchTests.HasAnchoredFolderSearch) return;

        var token = TestContext.Current.CancellationToken;
        using var files = new Folders();
        var file = files.Write("target/Station.ps1", "# disk needle");
        var renamed = Path.Combine(Path.GetDirectoryName(file)!, "station.ps1");
        if (!File.Exists(renamed)) return; // This is the case-insensitive volume regression.

        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var original = vm.SelectedDocument;
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(file, token);
        var draft = vm.SelectedDocument!;
        draft.Text = "# draft needle";
        vm.SelectedDocument = original;

        // A two-hop rename preserves the inode and also works with File.Move's no-replace check.
        var staged = file + ".rename";
        File.Move(file, staged);
        File.Move(staged, renamed);
        Assert.Equal(renamed, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!)));
        Assert.True(File.Exists(file));

        var search = await OpenFolderSearchAsync(shell.Window, await WaitForRowAsync(shell.Window, Path.GetDirectoryName(file)!));
        Submit(search, "needle");
        await UiTestHost.WaitForAsync(() => Results(search).ItemCount > 0);
        var match = Assert.Single(Results(search).Items.Cast<WorkspaceTextMatch>());
        Assert.Equal((renamed, "# draft needle", true), (match.FullPath, match.SourceLine, match.FromDraft));
        Assert.NotNull(match.Identity);
        Press(search, Key.Enter, PhysicalKey.Enter);
        await WaitForPreviewAsync(search, "# draft needle", "needle");
        Assert.Equal(2, vm.Documents.Count);
        Assert.Same(original, vm.SelectedDocument);
        Assert.Same(draft, vm.Documents.Single(document => document.SourcePath == file));
        Assert.True(draft.IsDirty);
        Assert.Equal("# disk needle", await File.ReadAllTextAsync(renamed, token));
    }

    [AvaloniaFact]
    public async Task LinuxReleasesPinnedDescriptorsOnWorkspaceSwapAndViewModelDisposal()
    {
        if (!WorkspaceTextSearchTests.IsSupportedLinux) return;

        var token = TestContext.Current.CancellationToken;
        using var first = new Folders();
        using var second = new Folders();
        var file = first.Write("target/match.ps1", "# needle");
        second.Write("target/match.ps1", "# next");
        Assert.False(WorkspaceTextSearchTests.LinuxHoldsDescriptor(first.Root));
        Assert.False(WorkspaceTextSearchTests.LinuxHoldsDescriptor(second.Root));
        await using (var shell = await UiTestHost.LaunchMainWindowAsync())
        {
            await shell.ViewModel.OpenFolderAsync(first.Root, token);
            Assert.True(WorkspaceTextSearchTests.LinuxHoldsDescriptor(first.Root));
            var folder = Path.GetDirectoryName(file)!;
            var search = await OpenFolderSearchAsync(shell.Window, await WaitForRowAsync(shell.Window, folder));
            Submit(search, "needle");
            await UiTestHost.WaitForAsync(() => Results(search).ItemCount == 1);
            Press(search, Key.Enter, PhysicalKey.Enter);
            await WaitForPreviewAsync(search, "# needle", "needle");
            Assert.True(WorkspaceTextSearchTests.LinuxHoldsDescriptor(first.Root));
            Assert.False(WorkspaceTextSearchTests.LinuxHoldsDescriptor(folder));
            Assert.False(WorkspaceTextSearchTests.LinuxHoldsDescriptor(file));
            Press(search, Key.Escape, PhysicalKey.Escape);
            await shell.ViewModel.OpenFolderAsync(second.Root, token);
            Assert.False(WorkspaceTextSearchTests.LinuxHoldsDescriptor(first.Root));
            Assert.True(WorkspaceTextSearchTests.LinuxHoldsDescriptor(second.Root));
        }
        Assert.False(WorkspaceTextSearchTests.LinuxHoldsDescriptor(second.Root));
    }

    [AvaloniaTheory]
    [InlineData("WorkspaceSearchMatchCase")]
    [InlineData("WorkspaceSearchQuery")]
    [InlineData(null)]
    public async Task PendingPreviewPublishesWithoutReclaimingFocus(string? focusTarget)
    {
        var token = TestContext.Current.CancellationToken;
        using var files = new Folders();
        var file = files.Write("target/match.ps1", "# needle");
        var service = new GatedSearch(file);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceTextSearch>(service));
        await shell.ViewModel.OpenFolderAsync(files.Root, token);
        var search = await OpenFolderSearchAsync(shell.Window, await WaitForRowAsync(shell.Window, Path.GetDirectoryName(file)!));
        var list = Results(search);
        Submit(search, "needle");
        Assert.Single(service.Scans).Complete();
        await UiTestHost.WaitForAsync(() => list.ContainerFromIndex(0) is { Bounds.Height: > 0 });
        var row = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
        Assert.True(row.Focus(NavigationMethod.Tab));
        Press(search, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => service.Reads.Count == 1);

        var target = UiTestHost.FindRequiredDescendant<Control>(search, focusTarget ?? "WorkspaceSearchQuery");
        Assert.True(target.Focus(NavigationMethod.Tab));
        if (focusTarget is null)
        {
            // Moving away and back must also retire the original focus grant.
            target = row;
            Assert.True(target.Focus(NavigationMethod.Tab));
        }

        service.Reads[0].Completion.SetResult("# needle");
        var preview = UiTestHost.FindRequiredDescendant<TextBox>(search, "WorkspaceSearchPreview");
        await UiTestHost.WaitForAsync(() => preview.IsEffectivelyVisible && preview.Text == "# needle");
        Assert.Same(target, search.FocusManager!.GetFocusedElement());
        Assert.Equal("needle", Assert.IsType<WorkspaceTextSearchViewModel>(search.DataContext).Query);
        Assert.False(Assert.IsType<WorkspaceTextSearchViewModel>(search.DataContext).MatchCase);
    }

    [AvaloniaTheory]
    [InlineData(RawInputModifiers.None, "")]
    [InlineData(RawInputModifiers.Shift, "e")]
    public async Task PendingPreviewDoesNotInterruptKeyboardNavigationInTheSameQueryBox(
        RawInputModifiers modifiers, string selectedText)
    {
        var token = TestContext.Current.CancellationToken;
        using var files = new Folders();
        var file = files.Write("target/match.ps1", "# needle");
        var service = new GatedSearch(file);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceTextSearch>(service));
        await shell.ViewModel.OpenFolderAsync(files.Root, token);
        var search = await OpenFolderSearchAsync(shell.Window, await WaitForRowAsync(shell.Window, Path.GetDirectoryName(file)!));
        var query = UiTestHost.FindRequiredDescendant<TextBox>(search, "WorkspaceSearchQuery");
        var list = Results(search);
        Submit(search, "needle");
        Assert.Single(service.Scans).Complete();
        await UiTestHost.WaitForAsync(() => list.SelectedItem is WorkspaceTextMatch);
        Assert.True(query.IsFocused);
        Assert.Equal(6, query.CaretIndex);
        Press(search, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => service.Reads.Count == 1);

        Press(search, Key.Left, PhysicalKey.ArrowLeft, modifiers);
        Assert.Equal(selectedText, query.SelectedText);
        var caret = query.CaretIndex;
        if (modifiers == RawInputModifiers.None) Assert.Equal(5, caret);
        Assert.True(query.IsFocused);
        service.Reads[0].Completion.SetResult("# needle");

        var preview = UiTestHost.FindRequiredDescendant<TextBox>(search, "WorkspaceSearchPreview");
        await UiTestHost.WaitForAsync(() => preview.IsEffectivelyVisible && preview.Text == "# needle" &&
            preview.SelectedText == "needle");
        Assert.Same(query, search.FocusManager!.GetFocusedElement());
        Assert.Equal(caret, query.CaretIndex);
        Assert.Equal(selectedText, query.SelectedText);
        Assert.Equal("needle", query.Text);
    }

    [AvaloniaFact]
    public async Task RetainedNativeReplyAfterParentRedirectCanOnlyProduceAReadOnlySnapshot()
    {
        if (!WorkspaceTextSearchTests.HasAnchoredFolderSearch || OperatingSystem.IsWindows()) return;

        const string originalText = "# needle\n# owned source";
        const string outsideText = "# needle\n# outside source";
        var token = TestContext.Current.CancellationToken;
        using var files = new Folders();
        using var outside = new Folders();
        var file = files.Write("target/nested/match.ps1", originalText);
        var external = outside.Write("match.ps1", outsideText);
        var nested = Path.GetDirectoryName(file)!;
        var folder = Path.GetDirectoryName(nested)!;
        var service = new RetainedReplySearch();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceTextSearch>(service));
        var vm = shell.ViewModel;
        var original = vm.SelectedDocument;
        await vm.OpenFolderAsync(files.Root, token);
        var search = await OpenFolderSearchAsync(shell.Window, await WaitForRowAsync(shell.Window, folder));
        Submit(search, "needle");
        await UiTestHost.WaitForAsync(() => Results(search).SelectedItem is WorkspaceTextMatch);
        var match = Assert.IsType<WorkspaceTextMatch>(Results(search).SelectedItem);
        Press(search, Key.Enter, PhysicalKey.Enter);
        var captured = await service.Captured.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.NotNull(captured);
        Assert.NotNull(captured.Identity);
        Assert.Equal(match.Identity, captured.Identity);
        Assert.Equal(originalText, captured.Text);

        Directory.Move(nested, Path.Combine(files.Root, "parked"));
        Directory.CreateSymbolicLink(nested, outside.Root);
        Assert.Equal(outsideText, await File.ReadAllTextAsync(file, token));
        service.Release.TrySetResult();
        var preview = await WaitForPreviewAsync(search, originalText, "needle");
        search.KeyTextInput("attempted edit");
        Assert.Equal(originalText, preview.Text);
        Assert.Same(original, Assert.Single(vm.Documents));
        Assert.Same(original, vm.SelectedDocument);
        Assert.Equal(outsideText, await File.ReadAllTextAsync(external, token));
    }

    [AvaloniaFact]
    public async Task SameTextAtTheSamePathDoesNotPreviewAReplacementFile()
    {
        if (!WorkspaceTextSearchTests.HasAnchoredFolderSearch) return;

        const string text = "# needle";
        var token = TestContext.Current.CancellationToken;
        using var files = new Folders();
        var file = files.Write("target/match.ps1", text);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var original = vm.SelectedDocument;
        await vm.OpenFolderAsync(files.Root, token);
        var search = await OpenFolderSearchAsync(shell.Window, await WaitForRowAsync(shell.Window, Path.GetDirectoryName(file)!));
        Submit(search, "needle");
        await UiTestHost.WaitForAsync(() => Results(search).SelectedItem is WorkspaceTextMatch { Identity: not null });
        File.Move(file, Path.Combine(files.Root, "parked.ps1"));
        files.Write("target/match.ps1", text);
        Press(search, Key.Enter, PhysicalKey.Enter);
        await WaitForStatusAsync(search, "That line changed");
        Assert.False(Assert.IsType<WorkspaceTextSearchViewModel>(search.DataContext).HasPreview);
        Assert.Same(original, Assert.Single(vm.Documents));
    }

    private static async Task<TextBox> WaitForPreviewAsync(Window search, string text, string selected)
    {
        var preview = UiTestHost.FindRequiredDescendant<TextBox>(search, "WorkspaceSearchPreview");
        await UiTestHost.WaitForAsync(() => search.IsVisible && preview.IsEffectivelyVisible && preview.IsFocused &&
            preview.Text == text && preview.SelectedText == selected);
        Assert.True(preview.IsReadOnly);
        return preview;
    }

    [AvaloniaFact]
    public async Task MissingNativeAnchorDoesNotOfferAnUnanchoredFolderSearch()
    {
        using var files = new Folders();
        var file = files.Write("target/match.ps1", "# needle");
        var service = new GatedSearch(file, capture: false);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceTextSearch>(service));
        var host = shell.Window;
        await shell.ViewModel.OpenFolderAsync(files.Root, TestContext.Current.CancellationToken);
        var row = await WaitForRowAsync(host, Path.GetDirectoryName(file)!);
        Assert.True(row.Focus(NavigationMethod.Directional));
        Press(host, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => row.ContextMenu?.IsOpen == true);
        Assert.DoesNotContain(row.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Find in Folder..."));
        Assert.Empty(service.Scans);
        Assert.Empty(service.Reads);
    }

    private static async Task WaitForStatusAsync(Window search, string expected)
    {
        var status = UiTestHost.FindRequiredDescendant<TextBlock>(search, "WorkspaceSearchStatus");
        await UiTestHost.WaitForAsync(() => status.Text?.StartsWith(expected, StringComparison.Ordinal) == true);
    }

    private static async Task<TreeViewItem> WaitForRowAsync(Window host, string folder)
    {
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(host, "SidebarExplorerTree");
        TreeViewItem? row = null;
        await UiTestHost.WaitForAsync(() => (row = tree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(item =>
            item.DataContext is FileExplorerItemViewModel entry && entry.FullPath == folder &&
            item.IsEffectivelyVisible && item.Bounds.Height > 0)) is not null);
        return row!;
    }

    private static async Task<Window> OpenFolderSearchAsync(Window host, TreeViewItem row, bool pointer = false)
    {
        if (pointer)
        {
            var header = row.GetVisualDescendants().OfType<Grid>().Single(grid =>
                grid.Name == "PART_Header" && ReferenceEquals(grid.TemplatedParent, row));
            Click(header, MouseButton.Right);
        }
        else
        {
            Assert.True(row.Focus(NavigationMethod.Directional));
            host.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            // Native dispatch can release Shift before delivering F10-up.
            host.KeyRelease(Key.F10, RawInputModifiers.None, PhysicalKey.F10, null);
        }

        MenuItem? action = null;
        await UiTestHost.WaitForAsync(() => row.ContextMenu is { IsOpen: true } menu &&
            (action = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Find in Folder..."))).Bounds.Width > 0);
        if (pointer)
        {
            Click(action!, MouseButton.Left);
        }
        else
        {
            var root = TopLevel.GetTopLevel(action!)!;
            var enabled = row.ContextMenu!.Items.OfType<MenuItem>().Where(item => item.IsEffectivelyEnabled).ToArray();
            Press(root, Key.Home, PhysicalKey.Home);
            for (var index = 0; index < Array.IndexOf(enabled, action); index++) Press(root, Key.Down, PhysicalKey.ArrowDown);
            Assert.True(action!.IsFocused);
            Press(root, Key.Enter, PhysicalKey.Enter);
        }

        Window? search = null;
        await UiTestHost.WaitForAsync(() => (search = host.OwnedWindows.SingleOrDefault(window => window.Title == "Find in Folder"))?.IsVisible == true &&
            UiTestHost.FindRequiredDescendant<TextBox>(search, "WorkspaceSearchQuery").IsKeyboardFocusWithin);
        return search!;
    }

    private static ListBox Results(Window search) => UiTestHost.FindRequiredDescendant<ListBox>(search, "WorkspaceSearchResults");

    private static void Submit(Window search, string query)
    {
        search.KeyTextInput(query);
        Press(search, Key.Enter, PhysicalKey.Enter);
    }

    private static void Press(TopLevel root, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None)
    {
        root.KeyPress(key, mods, physical, null);
        if (root.IsVisible) root.KeyRelease(key, mods, physical, null);
    }

    private static void Click(Control control, MouseButton button)
    {
        var root = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        root.MouseDown(point, button);
        root.MouseUp(point, button);
    }

    private sealed class Folders : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-find-folder-");
        public string Root => WorkspaceTextSearchTests.CanonicalFixtureRoot(_directory.FullName);

        public string Write(string relative, string text)
        {
            var path = Path.Combine(Root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }

        public void Dispose() => _directory.Delete(recursive: true);
    }

    private sealed class GatedSearch(string file, bool capture = true) : IWorkspaceTextSearch
    {
        public List<Scan> Scans { get; } = [];
        public List<Read> Reads { get; } = [];

        public Task<WorkspaceTextSearchResults> FindAsync(string root, string query, bool matchCase,
            IReadOnlyList<WorkspaceTextBuffer> openBuffers, CancellationToken cancellationToken, WorkspaceSearchPathFilter? files = null, WorkspaceRegexOptions? regex = null) =>
            throw new InvalidOperationException("Folder search must use its captured root.");

        public Task<string?> ReadSourceAsync(string root, string filePath, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Folder navigation must use its captured root.");

        public Task<IWorkspaceFolderSearchRoot?> CaptureFolderSearchRootAsync(string root, CancellationToken cancellationToken) =>
            Task.FromResult<IWorkspaceFolderSearchRoot?>(capture ? new Anchored(this, root, file) : null);

        private sealed class Anchored(GatedSearch owner, string root, string file) : IWorkspaceFolderSearchRoot
        {
            public Task<WorkspaceTextSearchResults> FindAsync(string folder, string query, bool matchCase,
                IReadOnlyList<WorkspaceTextBuffer> openBuffers, CancellationToken cancellationToken, WorkspaceSearchPathFilter? files = null, WorkspaceRegexOptions? regex = null)
            {
                var scan = new Scan(root, folder, cancellationToken, file, query);
                owner.Scans.Add(scan);
                return scan.Completion.Task;
            }

            public async Task<WorkspaceFolderTextSource?> ReadSourceAsync(string folder, string filePath, CancellationToken cancellationToken)
            {
                var read = new Read(root, filePath, cancellationToken);
                owner.Reads.Add(read);
                return await read.Completion.Task is { } text ? new(text, new GatedFileIdentity(filePath)) : null;
            }

            public void Dispose() { }
        }

        public sealed record Scan(string Root, string Folder, CancellationToken Token, string Path, string Query)
        {
            public TaskCompletionSource<WorkspaceTextSearchResults> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public void Complete() => Completion.SetResult(new(
                [new(Path, "match.ps1", 1, 3, "# " + Query, "# ", Query, "", false, Identity: new GatedFileIdentity(Path))],
                false, false, 0));
        }

        public sealed record Read(string Root, string Path, CancellationToken Token)
        {
            public TaskCompletionSource<string?> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    private sealed record GatedFileIdentity(string Path) : WorkspaceSearchFileIdentity;

    private sealed class RetainedReplySearch : IWorkspaceTextSearch
    {
        private readonly WorkspaceTextSearch _inner = new();
        internal TaskCompletionSource<WorkspaceFolderTextSource?> Captured { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<WorkspaceTextSearchResults> FindAsync(string root, string query, bool matchCase,
            IReadOnlyList<WorkspaceTextBuffer> openBuffers, CancellationToken cancellationToken, WorkspaceSearchPathFilter? files = null, WorkspaceRegexOptions? regex = null) =>
            throw new NotSupportedException();

        public Task<string?> ReadSourceAsync(string root, string filePath, CancellationToken cancellationToken) => throw new NotSupportedException();

        public async Task<IWorkspaceFolderSearchRoot?> CaptureFolderSearchRootAsync(string root, CancellationToken cancellationToken) =>
            await _inner.CaptureFolderSearchRootAsync(root, cancellationToken) is { } anchor ? new DelayedAnchor(this, anchor) : null;

        private sealed class DelayedAnchor(RetainedReplySearch owner, IWorkspaceFolderSearchRoot anchor) : IWorkspaceFolderSearchRoot
        {
            public Task<WorkspaceTextSearchResults> FindAsync(string folder, string query, bool matchCase,
                IReadOnlyList<WorkspaceTextBuffer> openBuffers, CancellationToken cancellationToken, WorkspaceSearchPathFilter? files = null, WorkspaceRegexOptions? regex = null) =>
                anchor.FindAsync(folder, query, matchCase, openBuffers, cancellationToken, files, regex);

            public async Task<WorkspaceFolderTextSource?> ReadSourceAsync(string folder, string path, CancellationToken cancellationToken)
            {
                var snapshot = await anchor.ReadSourceAsync(folder, path, cancellationToken);
                owner.Captured.TrySetResult(snapshot);
                await owner.Release.Task.WaitAsync(cancellationToken);
                return snapshot;
            }

            public void Dispose() => anchor.Dispose();
        }
    }
}
