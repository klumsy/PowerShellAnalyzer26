using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerTransferUiTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task MixedCutMovesTheFolderOnceAndRetargetsBothDraftsAndBreakpoints()
    {
        using var files = new Fixture();
        const string savedNotes = "Write-Output 'Release notes'\n";
        var notes = Path.Combine(files.Root, "Release Notes.ps1");
        var destinationFolder = Path.Combine(files.Archive, "Plans");
        var destinationScript = Path.Combine(destinationFolder, "Deploy.ps1");
        var destinationNotes = Path.Combine(files.Archive, "Release Notes.ps1");
        await File.WriteAllTextAsync(notes, savedNotes, Token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        window.Width = 930;
        window.Height = 650;
        window.SetSidebarPaneWidth(180);
        await vm.OpenFolderAsync(files.Root, Token);
        var (tree, bar) = GetExplorer(window);
        var plans = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Plans);
        var archive = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Archive);
        var entry = Assert.Single(vm.FileExplorerItems, item => item.FullPath == notes);
        plans.IsExpanded = true;
        await UiTestHost.WaitForAsync(() => plans.ChildrenLoaded);
        var child = Assert.Single(plans.Children, item => item.FullPath == files.SourceFile);

        await vm.OpenDocumentFromPathAsync(files.SourceFile, Token);
        var script = vm.SelectedDocument!;
        script.CaretLine = 1;
        await vm.ToggleBreakpointCommand.ExecuteAsync(null);
        script.Text += "\n# Deploy draft";
        await vm.OpenDocumentFromPathAsync(notes, Token);
        var notesDocument = vm.SelectedDocument!;
        var runspace = Assert.Single(vm.Runspaces);
        await runspace.Session.AddNamedBreakpointAsync(BreakpointKind.Command, "Write-Output", sourcePath: notes, cancellationToken: Token);
        notesDocument.Text += "# Notes draft";
        var documents = vm.Documents.ToArray();
        var breakpoints = runspace.Session.GetBreakpointSnapshot();

        await FocusAsync(tree, vm, plans);
        SelectAdditionally(window, Assert.IsType<TreeViewItem>(FindRow(tree, child)));
        var notesRow = Assert.IsType<TreeViewItem>(FindRow(tree, entry));
        SelectAdditionally(window, notesRow);
        await UiTestHost.WaitForAsync(() => tree.SelectedItems.Count == 3);
        await UiTestHost.WaitForAsync(() => HeadingFits("3 selected"));
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => notesRow.ContextMenu is { IsOpen: true });
        Click(Assert.Single(notesRow.ContextMenu!.Items.OfType<MenuItem>(), action => Equals(action.Header, "Cut Selected Items")));
        await UiTestHost.WaitForAsync(() => bar.IsEffectivelyVisible && vm.ExplorerTransferName == "2 items");
        Assert.Equal("CUT", vm.ExplorerTransferLabel);
        Assert.Equal(string.Join(Environment.NewLine, files.Plans, notes), vm.ExplorerTransferHint);
        Assert.True(File.Exists(files.SourceFile));
        Assert.Contains("cut", bar.Classes);

        await FocusAsync(tree, vm, archive);
        await UiTestHost.WaitForAsync(() => HeadingFits("Explorer"));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-batch-cut-180.png", shell.ContentRoot)));
        Press(window, Key.V, PhysicalKey.V, PasteModifier());
        await UiTestHost.WaitForAsync(() => !vm.HasExplorerTransfer && vm.SelectedFileExplorerItem?.FullPath == destinationFolder);
        Assert.StartsWith("Moved 2 items to Archive.", vm.StatusText);
        Assert.Contains("Moved 2 workspace breakpoints.", vm.StatusText);
        Assert.True(archive.IsExpanded);
        Assert.True(Assert.Single(archive.Children, item => item.FullPath == destinationFolder).IsExpanded);
        Assert.False(Directory.Exists(files.Plans));
        Assert.False(File.Exists(notes));
        Assert.Equal(Fixture.Saved, await File.ReadAllTextAsync(destinationScript, Token));
        Assert.Equal(savedNotes, await File.ReadAllTextAsync(destinationNotes, Token));
        Assert.Equal(documents, vm.Documents);
        Assert.Same(notesDocument, vm.SelectedDocument);
        Assert.Equal(destinationScript, script.SourcePath);
        Assert.Equal(destinationNotes, notesDocument.SourcePath);
        Assert.True(script.IsDirty && notesDocument.IsDirty);
        Assert.EndsWith("# Deploy draft", script.Text);
        Assert.EndsWith("# Notes draft", notesDocument.Text);
        var moved = runspace.Session.GetBreakpointSnapshot().ToDictionary(point => point.Id);
        Assert.All(breakpoints, point => Assert.Equal(point with
        {
            Path = point.Kind == BreakpointKind.Line ? destinationScript : destinationNotes
        }, moved[point.Id]));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-batch-moved-180.png", shell.ContentRoot)));

        bool HeadingFits(string text)
        {
            var heading = UiTestHost.FindRequiredDescendant<TextBlock>(window, "ExplorerHeading");
            using var full = new TextLayout(text, new Typeface(heading.FontFamily, heading.FontStyle, heading.FontWeight, heading.FontStretch),
                heading.FontSize, heading.Foreground);
            return heading.Text == text && heading.Bounds.Width >= full.WidthIncludingTrailingWhitespace;
        }
    }

    [AvaloniaFact]
    public async Task KeyboardCutAndRootPasteMoveBothSelectedFilesWithoutOpeningThem()
    {
        using var files = new Fixture();
        var notes = Path.Combine(files.Plans, "Notes.ps1");
        await File.WriteAllTextAsync(notes, "Notes", Token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        var documents = vm.Documents.ToArray();
        await vm.OpenFolderAsync(files.Root, Token);
        var (tree, _) = GetExplorer(window);
        var plans = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Plans);
        plans.IsExpanded = true;
        await UiTestHost.WaitForAsync(() => plans.ChildrenLoaded);
        var script = Assert.Single(plans.Children, item => item.FullPath == files.SourceFile);
        var note = Assert.Single(plans.Children, item => item.FullPath == notes);
        await FocusAsync(tree, vm, script);
        SelectAdditionally(window, Assert.IsType<TreeViewItem>(FindRow(tree, note)));
        await UiTestHost.WaitForAsync(() => tree.SelectedItems.Count == 2);
        Press(window, Key.X, PhysicalKey.X, PasteModifier());
        Assert.True(vm.HasExplorerCut);
        Assert.Equal("2 items", vm.ExplorerTransferName);
        Click(UiTestHost.FindRequiredDescendant<Button>(window, "ExplorerPasteRoot"));
        await UiTestHost.WaitForAsync(() => !vm.HasExplorerTransfer);
        Assert.StartsWith("Moved 2 items to workspace root.", vm.StatusText);
        Assert.Equal(Fixture.Saved, await File.ReadAllTextAsync(Path.Combine(files.Root, "Deploy.ps1"), Token));
        Assert.Equal("Notes", await File.ReadAllTextAsync(Path.Combine(files.Root, "Notes.ps1"), Token));
        Assert.Empty(Directory.EnumerateFileSystemEntries(files.Plans));
        Assert.Equal(documents, vm.Documents);
    }

    [AvaloniaFact]
    public async Task BatchMovePreflightsTheWholeSetAndKeepsAnUnappliedCutForAnotherDestination()
    {
        using var files = new Fixture();
        var notes = Path.Combine(files.Root, "Notes.ps1");
        var duplicate = Path.Combine(files.Root, "Deploy.ps1");
        await File.WriteAllTextAsync(notes, "Notes", Token);
        await File.WriteAllTextAsync(duplicate, "Second Deploy", Token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(files.Root, Token);
        var plans = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Plans);
        var archive = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Archive);
        var note = Assert.Single(vm.FileExplorerItems, item => item.FullPath == notes);
        var other = Assert.Single(vm.FileExplorerItems, item => item.FullPath == duplicate);
        plans.IsExpanded = true;
        await UiTestHost.WaitForAsync(() => plans.ChildrenLoaded);
        var script = Assert.Single(plans.Children, item => item.FullPath == files.SourceFile);

        Assert.True(vm.StageExplorerTransferSelection([script, other], cut: true));
        await Assert.IsType<Func<Task>>(vm.CaptureExplorerPaste(archive))();
        Assert.Contains("More than one selected item", vm.StatusText);
        Assert.Empty(Directory.EnumerateFileSystemEntries(files.Archive));

        Assert.True(vm.StageExplorerTransferSelection([plans, note], cut: true));
        await Assert.IsType<Func<Task>>(vm.CaptureExplorerPaste(plans))();
        Assert.Contains("outside Plans", vm.StatusText);
        await Assert.IsType<Func<Task>>(vm.CaptureExplorerPaste(null))();
        Assert.Contains("already in the destination", vm.StatusText);

        Assert.True(vm.StageExplorerTransferSelection([note, script], cut: true));
        await File.WriteAllTextAsync(files.ArchivedFile, "Do not overwrite", Token);
        await Assert.IsType<Func<Task>>(vm.CaptureExplorerPaste(archive))();
        Assert.Contains("Nothing was moved", vm.StatusText);
        Assert.Equal("Do not overwrite", await File.ReadAllTextAsync(files.ArchivedFile, Token));
        Assert.True(vm.HasExplorerCut);
        File.Delete(files.ArchivedFile);
        File.Delete(files.SourceFile);
        await Assert.IsType<Func<Task>>(vm.CaptureExplorerPaste(archive))();
        Assert.Contains("is missing or has changed type", vm.StatusText);
        Assert.True(File.Exists(notes));
        Assert.Empty(Directory.EnumerateFileSystemEntries(files.Archive));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BatchMoveKeepsCommittedItemsAndDoesNotRevealOverANewerSelection(bool cancel)
    {
        using var files = new Fixture();
        var notes = Path.Combine(files.Root, "Notes.ps1");
        var other = Path.Combine(files.Root, "Retain.ps1");
        await File.WriteAllTextAsync(notes, "Notes", Token);
        await File.WriteAllTextAsync(other, "Keep selection", Token);
        var gated = new GatedEntryMove("Plans");
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(gated));
        var vm = shell.ViewModel;
        var window = shell.Window;
        await vm.OpenFolderAsync(files.Root, Token);
        var (tree, bar) = GetExplorer(window);
        var plans = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Plans);
        var archive = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Archive);
        var note = Assert.Single(vm.FileExplorerItems, item => item.FullPath == notes);
        var retain = Assert.Single(vm.FileExplorerItems, item => item.FullPath == other);
        await vm.OpenDocumentFromPathAsync(notes, Token);
        var draft = vm.SelectedDocument!;
        draft.Text = "Unsaved notes";
        Assert.True(vm.StageExplorerTransferSelection([note, plans], cut: true));
        await FocusAsync(tree, vm, archive);
        Press(window, Key.V, PhysicalKey.V, PasteModifier());
        await gated.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.True(vm.IsExplorerTransferRunning);
        var published = Path.Combine(files.Archive, "Notes.ps1");
        Assert.Equal("Notes", await File.ReadAllTextAsync(published, Token));
        Assert.Equal(published, draft.SourcePath);
        await FocusAsync(tree, vm, retain);
        if (cancel)
        {
            Press(window, Key.Escape, PhysicalKey.Escape);
            await gated.Canceled.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        }
        else
        {
            Directory.CreateDirectory(Path.Combine(files.Archive, "Plans"));
            gated.Finish.TrySetResult();
        }
        await UiTestHost.WaitForAsync(() => !vm.IsExplorerTransferRunning && !bar.IsEffectivelyVisible);

        Assert.StartsWith("Moved 1 of 2 items.", vm.StatusText);
        Assert.Contains(cancel ? "Move canceled" : "Could not move Plans", vm.StatusText);
        Assert.False(File.Exists(notes));
        Assert.True(File.Exists(files.SourceFile));
        Assert.Equal("Unsaved notes", draft.Text);
        Assert.Same(retain, vm.SelectedFileExplorerItem);
        Assert.False(archive.IsExpanded);
    }

    [AvaloniaFact]
    public async Task SelectedFolderAndFileCopyTogetherWithoutDuplicatingSelectedDescendantsOrSavingDrafts()
    {
        using var files = new Fixture();
        var notes = Path.Combine(files.Root, "Release Notes.ps1");
        await File.WriteAllTextAsync(notes, "# Release notes", Token);
        Directory.CreateDirectory(Path.Combine(files.Plans, "Empty"));
        var payload = Path.Combine(files.Plans, "payload.bin");
        byte[] bytes = [0, 1, 255, 42];
        await File.WriteAllBytesAsync(payload, bytes, Token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        window.Width = 960;
        window.Height = 640;
        window.SetSidebarPaneWidth(235);
        await vm.OpenFolderAsync(files.Root, Token);
        var (tree, bar) = GetExplorer(window);
        var plans = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Plans);
        var archive = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Archive);
        var entry = Assert.Single(vm.FileExplorerItems, item => item.FullPath == notes);
        plans.IsExpanded = true;
        await UiTestHost.WaitForAsync(() => plans.ChildrenLoaded);
        var child = Assert.Single(plans.Children, item => item.FullPath == files.SourceFile);
        await vm.OpenDocumentFromPathAsync(files.SourceFile, Token);
        var draft = vm.SelectedDocument!;
        draft.Text = "'not saved'";
        var tabs = vm.Documents.ToArray();
        await FocusAsync(tree, vm, plans);
        SelectAdditionally(window, Assert.IsType<TreeViewItem>(FindRow(tree, child)));
        var notesRow = Assert.IsType<TreeViewItem>(FindRow(tree, entry));
        SelectAdditionally(window, notesRow);
        await UiTestHost.WaitForAsync(() => tree.SelectedItems.Count == 3);
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => notesRow.ContextMenu is { IsOpen: true });
        Click(Assert.Single(notesRow.ContextMenu!.Items.OfType<MenuItem>(), action => Equals(action.Header, "Copy Selected Items")));
        await UiTestHost.WaitForAsync(() => bar.IsEffectivelyVisible && vm.ExplorerTransferName == "2 items");
        Assert.Equal(string.Join(Environment.NewLine, files.Plans, notes), vm.ExplorerTransferHint);
        plans.IsExpanded = false;
        await FocusAsync(tree, vm, archive);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-copy-selection.png", shell.ContentRoot)));
        Press(window, Key.V, PhysicalKey.V, PasteModifier());
        await UiTestHost.WaitForAsync(() => vm.StatusText.StartsWith("Copied 2 items to Archive.", StringComparison.Ordinal)
            && !vm.IsExplorerTransferRunning);
        Assert.True(archive.IsExpanded);
        var copied = Path.Combine(files.Archive, "Plans");
        Assert.Equal(Fixture.Saved, await File.ReadAllTextAsync(Path.Combine(copied, "Deploy.ps1"), Token));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(copied, "payload.bin"), Token));
        Assert.True(Directory.Exists(Path.Combine(copied, "Empty")));
        Assert.Equal("# Release notes", await File.ReadAllTextAsync(Path.Combine(files.Archive, "Release Notes.ps1"), Token));
        Assert.Equal(2, Directory.EnumerateFileSystemEntries(files.Archive).Count());
        Assert.Equal(tabs, vm.Documents);
        Assert.Same(draft, vm.SelectedDocument);
        Assert.Equal("'not saved'", draft.Text);
    }

    private static void SelectAdditionally(Window window, TreeViewItem row)
    {
        var point = row.TranslatePoint(new Point(48, 11), window)!.Value;
        window.MouseDown(point, MouseButton.Left, RawInputModifiers.Control);
        window.MouseUp(point, MouseButton.Left, RawInputModifiers.Control);
    }

    [AvaloniaFact]
    public async Task BatchCopyRejectsDuplicateNamesDescendantAndOccupiedDestinationsBeforeAnyWrite()
    {
        using var files = new Fixture();
        var notes = Path.Combine(files.Root, "Notes.ps1");
        var duplicate = Path.Combine(files.Root, "Deploy.ps1");
        await File.WriteAllTextAsync(notes, "Notes", Token);
        await File.WriteAllTextAsync(duplicate, "Second source", Token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(files.Root, Token);
        var plans = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Plans);
        var archive = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Archive);
        plans.IsExpanded = true;
        await UiTestHost.WaitForAsync(() => plans.ChildrenLoaded);
        var deploy = Assert.Single(plans.Children, item => item.FullPath == files.SourceFile);
        var note = Assert.Single(vm.FileExplorerItems, item => item.FullPath == notes);
        var other = Assert.Single(vm.FileExplorerItems, item => item.FullPath == duplicate);

        Assert.True(vm.StageExplorerTransferSelection([deploy, other]));
        await Assert.IsType<Func<Task>>(vm.CaptureExplorerPaste(archive))();
        Assert.Contains("More than one selected item", vm.StatusText);
        Assert.Empty(Directory.EnumerateFileSystemEntries(files.Archive));

        Assert.True(vm.StageExplorerTransferSelection([note, plans]));
        await Assert.IsType<Func<Task>>(vm.CaptureExplorerPaste(plans))();
        Assert.Contains("outside Plans", vm.StatusText);
        Assert.Equal(files.SourceFile, Assert.Single(Directory.EnumerateFileSystemEntries(files.Plans)));

        Assert.True(vm.StageExplorerTransferSelection([note, deploy]));
        var paste = Assert.IsType<Func<Task>>(vm.CaptureExplorerPaste(archive));
        await File.WriteAllTextAsync(files.ArchivedFile, "Do not overwrite", Token);
        await paste();
        Assert.Contains("Nothing was copied", vm.StatusText);
        Assert.Equal(files.ArchivedFile, Assert.Single(Directory.EnumerateFileSystemEntries(files.Archive)));
        Assert.Equal("Do not overwrite", await File.ReadAllTextAsync(files.ArchivedFile, Token));

        File.Delete(files.SourceFile);
        await vm.RefreshFileExplorerCommand.ExecuteAsync(null);
        await Assert.IsType<Func<Task>>(vm.CaptureExplorerPaste(archive))();
        Assert.Contains("staged Explorer selection changed", vm.StatusText);
        Assert.False(vm.HasExplorerTransfer);
        Assert.Equal(files.ArchivedFile, Assert.Single(Directory.EnumerateFileSystemEntries(files.Archive)));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LaterFailureOrCancellationReportsExactlyWhichPartOfTheBatchFinished(bool cancel)
    {
        using var files = new Fixture();
        var notes = Path.Combine(files.Root, "Notes.ps1");
        await File.WriteAllTextAsync(notes, "Notes", Token);
        var gated = new CancelableFolderCopy();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(gated));
        var vm = shell.ViewModel;
        var window = shell.Window;
        await vm.OpenFolderAsync(files.Root, Token);
        var (tree, bar) = GetExplorer(window);
        var plans = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Plans);
        var archive = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Archive);
        var note = Assert.Single(vm.FileExplorerItems, item => item.FullPath == notes);
        Assert.True(vm.StageExplorerTransferSelection([note, plans]));
        await FocusAsync(tree, vm, archive);
        Press(window, Key.V, PhysicalKey.V, PasteModifier());
        await gated.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.True(vm.IsExplorerTransferRunning);
        var finished = Path.Combine(files.Archive, "Notes.ps1");
        Assert.Equal("Notes", await File.ReadAllTextAsync(finished, Token));
        if (cancel)
        {
            Press(window, Key.Escape, PhysicalKey.Escape);
            await gated.Canceled.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        }
        else gated.Finish.TrySetResult(false);
        await UiTestHost.WaitForAsync(() => !vm.IsExplorerTransferRunning);
        Assert.StartsWith("Copied 1 of 2 items.", vm.StatusText);
        Assert.Contains(cancel ? "Copy canceled" : "The target appeared", vm.StatusText);
        Assert.Equal(finished, Assert.Single(Directory.EnumerateFileSystemEntries(files.Archive)));
        Assert.Equal("Notes", await File.ReadAllTextAsync(notes, Token));
        Assert.Equal(!cancel, bar.IsEffectivelyVisible);
        Assert.Same(archive, vm.SelectedFileExplorerItem);
    }

    [AvaloniaFact]
    public async Task SuccessfulBatchDoesNotRevealOverANewerExplorerSelection()
    {
        using var files = new Fixture();
        var notes = Path.Combine(files.Root, "Notes.ps1");
        await File.WriteAllTextAsync(notes, "Notes", Token);
        var gated = new CancelableFolderCopy();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(gated));
        var vm = shell.ViewModel;
        var window = shell.Window;
        await vm.OpenFolderAsync(files.Root, Token);
        var (tree, _) = GetExplorer(window);
        var plans = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Plans);
        var archive = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Archive);
        var note = Assert.Single(vm.FileExplorerItems, item => item.FullPath == notes);
        await FocusAsync(tree, vm, plans);
        var noteRow = Assert.IsType<TreeViewItem>(FindRow(tree, note));
        SelectAdditionally(window, noteRow);
        Press(window, Key.C, PhysicalKey.C, PasteModifier());
        Assert.Equal("2 items", vm.ExplorerTransferName);
        await FocusAsync(tree, vm, archive);
        Press(window, Key.V, PhysicalKey.V, PasteModifier());
        await gated.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);

        SelectAdditionally(window, noteRow);
        await UiTestHost.WaitForAsync(() => tree.SelectedItems.Count == 2);
        gated.Finish.TrySetResult(true);
        await UiTestHost.WaitForAsync(() => !vm.IsExplorerTransferRunning);

        Assert.StartsWith("Copied 2 items to Archive.", vm.StatusText);
        Assert.Equal("Notes", await File.ReadAllTextAsync(Path.Combine(files.Archive, "Notes.ps1"), Token));
        Assert.Equal(Fixture.Saved, await File.ReadAllTextAsync(Path.Combine(files.Archive, "Plans", "Deploy.ps1"), Token));
        Assert.False(archive.IsExpanded);
        Assert.Equal(2, tree.SelectedItems.Count);
        Assert.Contains(archive, tree.SelectedItems.Cast<FileExplorerItemViewModel>());
        Assert.Contains(note, tree.SelectedItems.Cast<FileExplorerItemViewModel>());
    }

    [Fact]
    public async Task FolderCopyPreservesSavedBytesAndEmptyFoldersAndNeverOverwrites()
    {
        using var files = new Fixture();
        var service = new WorkspaceFileService();
        var nested = Directory.CreateDirectory(Path.Combine(files.Plans, "Nested", "Empty"));
        var payload = Path.Combine(nested.Parent!.FullName, "Payload.bin");
        byte[] bytes = [0, 0xFF, 3, 48, 0];
        await File.WriteAllBytesAsync(payload, bytes, Token);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(files.SourceFile, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        await service.CopyWorkspaceDirectoryAsync(files.Root, [], ["Archive"], "Plans", "Plans", Token);
        var copy = Path.Combine(files.Archive, "Plans");
        Assert.Equal(Fixture.Saved, await File.ReadAllTextAsync(Path.Combine(copy, "Deploy.ps1"), Token));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(copy, "Nested", "Payload.bin"), Token));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(copy, "Nested", "Empty")));
        if (!OperatingSystem.IsWindows())
            Assert.True(File.GetUnixFileMode(Path.Combine(copy, "Deploy.ps1")).HasFlag(UnixFileMode.UserExecute));

        var copiedScript = Path.Combine(copy, "Deploy.ps1");
        await File.WriteAllTextAsync(copiedScript, "destination change", Token);
        var collision = await Assert.ThrowsAsync<IOException>(() => service.CopyWorkspaceDirectoryAsync(
            files.Root, [], ["Archive"], "Plans", "Plans", Token));
        Assert.Contains("exist", collision.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("destination change", await File.ReadAllTextAsync(copiedScript, Token));
        Assert.Equal(Fixture.Saved, await File.ReadAllTextAsync(files.SourceFile, Token));
        Assert.Equal(copy, Assert.Single(Directory.EnumerateFileSystemEntries(files.Archive)));
    }

    [Fact]
    public async Task FolderCopyRejectsDescendantsLinksAndExcessDepthWithoutLeavingAStagingTree()
    {
        using var files = new Fixture();
        var service = new WorkspaceFileService();
        var nested = Directory.CreateDirectory(Path.Combine(files.Plans, "Nested"));
        await Assert.ThrowsAsync<IOException>(() => service.CopyWorkspaceDirectoryAsync(files.Root, [], ["Plans", "Nested"], "Plans", "Copy", Token));
        if (!OperatingSystem.IsWindows() && Directory.Exists(Path.Combine(files.Root, "plans", "Nested")))
            await Assert.ThrowsAsync<IOException>(() => service.CopyWorkspaceDirectoryAsync(files.Root, [], ["plans", "Nested"], "Plans", "Copy", Token));
        Assert.Empty(nested.EnumerateFileSystemInfos());

        if (!OperatingSystem.IsWindows())
        {
            var link = Path.Combine(nested.FullName, "External.ps1");
            File.CreateSymbolicLink(link, files.SourceFile);
            Directory.CreateSymbolicLink(Path.Combine(files.Root, "Alias"), files.Archive);
            await Assert.ThrowsAsync<IOException>(() => service.CopyWorkspaceDirectoryAsync(files.Root, [], ["Archive"], "Plans", "Copy", Token));
            await Assert.ThrowsAsync<IOException>(() => service.CopyWorkspaceDirectoryAsync(files.Root, [], ["Alias"], "Plans", "Copy", Token));
            Assert.Empty(Directory.EnumerateFileSystemEntries(files.Archive));
            File.Delete(link);
        }

        for (var depth = 0; depth < 66; depth++) nested = nested.CreateSubdirectory("d");
        var limit = await Assert.ThrowsAsync<IOException>(() => service.CopyWorkspaceDirectoryAsync(files.Root, [], ["Archive"], "Plans", "Copy", Token));
        Assert.Contains("64 levels", limit.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(files.Archive));
        Assert.True(File.Exists(files.SourceFile));
    }

    [Fact]
    public async Task ExplorerListingsDoNotExposeTheTransferStagingName()
    {
        using var files = new Fixture();
        Directory.CreateDirectory(Path.Combine(files.Archive, $".psa-copy-{Guid.NewGuid():N}.tmp"));
        const string userName = ".psa-copy-not-a-guid.tmp";
        await File.WriteAllTextAsync(Path.Combine(files.Archive, userName), "ordinary", Token);
        Assert.Equal(userName, Assert.Single(await new WorkspaceFileService().GetEntriesAsync(files.Archive, Token)).Name);
    }

    [AvaloniaFact]
    public async Task FolderCopyMenuAndKeyboardPasteRevealTheCopyWithoutOpeningOrRetargetingDocuments()
    {
        using var files = new Fixture();
        Directory.CreateDirectory(Path.Combine(files.Plans, "Empty"));
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        window.Width = 900;
        window.Height = 650;
        window.SetSidebarPaneWidth(180);
        await vm.OpenFolderAsync(files.Root, Token);
        var (tree, bar) = GetExplorer(window);
        var plans = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Plans);
        var archive = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Archive);
        await vm.OpenDocumentFromPathAsync(files.SourceFile, Token);
        var document = vm.SelectedDocument!;
        document.CaretLine = 1;
        await vm.ToggleBreakpointCommand.ExecuteAsync(null);
        var runspace = Assert.Single(vm.Runspaces);
        var point = Assert.Single(runspace.Session.GetBreakpointSnapshot(), breakpoint => breakpoint.IsWorkspaceOwned);
        document.Text = "'Private draft'";
        var tabs = vm.Documents.Count;

        var plansRow = await FocusAsync(tree, vm, plans);
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => plansRow.ContextMenu is { IsOpen: true } menu &&
            menu.Items.OfType<MenuItem>().Any(option => Equals(option.Header, "Copy Folder") && option.Bounds.Width > 0));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-folder-copy-menu-180.png", shell.ContentRoot)));
        Click(Assert.Single(plansRow.ContextMenu!.Items.OfType<MenuItem>(), option => Equals(option.Header, "Copy Folder")));
        await UiTestHost.WaitForAsync(() => bar.IsEffectivelyVisible && vm.ExplorerTransferName == "Plans");
        await FocusAsync(tree, vm, archive);
        Press(window, Key.V, PhysicalKey.V, PasteModifier());
        var copied = Path.Combine(files.Archive, "Plans");
        await UiTestHost.WaitForAsync(() => vm.SelectedFileExplorerItem?.FullPath == copied &&
            FindRow(tree, vm.SelectedFileExplorerItem!)?.IsKeyboardFocusWithin == true);
        Assert.True(archive.IsExpanded);
        Assert.True(vm.SelectedFileExplorerItem!.IsDirectory);
        Assert.Equal(Fixture.Saved, await File.ReadAllTextAsync(Path.Combine(copied, "Deploy.ps1"), Token));
        Assert.True(Directory.Exists(Path.Combine(copied, "Empty")));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-folder-copy-result-180.png", shell.ContentRoot)));

        await FocusAsync(tree, vm, plans);
        Press(window, Key.C, PhysicalKey.C, PasteModifier());
        Click(UiTestHost.FindRequiredDescendant<Button>(window, "ExplorerPasteRoot"));
        var rootCopy = Path.Combine(files.Root, "Plans copy");
        await UiTestHost.WaitForAsync(() => vm.SelectedFileExplorerItem?.FullPath == rootCopy);
        Assert.Equal(Fixture.Saved, await File.ReadAllTextAsync(Path.Combine(rootCopy, "Deploy.ps1"), Token));
        Assert.Equal(tabs, vm.Documents.Count);
        Assert.Same(document, vm.SelectedDocument);
        Assert.Equal(files.SourceFile, document.SourcePath);
        Assert.True(document.IsDirty);
        Assert.Equal("'Private draft'", document.Text);
        Assert.Equal(point, Assert.Single(runspace.Session.GetBreakpointSnapshot(), item => item.IsWorkspaceOwned));
    }

    [AvaloniaFact]
    public async Task EscapeCancelsAnActiveFolderCopyAndClearsTheTransferBar()
    {
        using var files = new Fixture();
        var gated = new CancelableFolderCopy();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(gated));
        var vm = shell.ViewModel;
        var window = shell.Window;
        await vm.OpenFolderAsync(files.Root, Token);
        var (tree, bar) = GetExplorer(window);
        var plans = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Plans);
        var archive = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Archive);
        await FocusAsync(tree, vm, plans);
        Press(window, Key.C, PhysicalKey.C, PasteModifier());
        await FocusAsync(tree, vm, archive);
        Press(window, Key.V, PhysicalKey.V, PasteModifier());
        await gated.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.True(bar.IsEffectivelyVisible);
        Press(window, Key.Escape, PhysicalKey.Escape);
        await gated.Canceled.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.False(bar.IsEffectivelyVisible);
        Assert.False(vm.HasExplorerTransfer);
        Assert.Empty(Directory.EnumerateFileSystemEntries(files.Archive));
    }

    internal sealed class GatedEntryMove(string gatedName) : IWorkspaceFileService
    {
        private readonly WorkspaceFileService _inner = new();
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Canceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task MoveWorkspaceEntryAsync(string root, IReadOnlyList<string> from, IReadOnlyList<string> to,
            string name, bool directory, CancellationToken token)
        {
            if (name == gatedName)
            {
                Started.TrySetResult();
                try { await Finish.Task.WaitAsync(token); }
                finally { if (token.IsCancellationRequested) Canceled.TrySetResult(); }
            }
            await _inner.MoveWorkspaceEntryAsync(root, from, to, name, directory, token);
        }

        public Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string path, CancellationToken token) => _inner.GetEntriesAsync(path, token);
        public Task<string> ReadAllTextAsync(string path, CancellationToken token) => _inner.ReadAllTextAsync(path, token);
        public Task WriteAllTextAsync(string path, string content, CancellationToken token) => _inner.WriteAllTextAsync(path, content, token);
        public Task<WorkspaceFileWriteResult> WriteExistingTextIfUnchangedAsync(string path, string expected, string text, CancellationToken token) =>
            _inner.WriteExistingTextIfUnchangedAsync(path, expected, text, token);
        public Task CreateNewTextAsync(string path, string text, CancellationToken token) => _inner.CreateNewTextAsync(path, text, token);
    }

    private sealed class CancelableFolderCopy : IWorkspaceFileService
    {
        private readonly WorkspaceFileService _inner = new();
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Canceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<bool> Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task CopyWorkspaceDirectoryAsync(string root, IReadOnlyList<string> from, IReadOnlyList<string> to,
            string sourceName, string copyName, CancellationToken token)
        {
            Started.TrySetResult();
            try
            {
                if (!await Finish.Task.WaitAsync(token)) throw new IOException("The target appeared during the copy.");
                await _inner.CopyWorkspaceDirectoryAsync(root, from, to, sourceName, copyName, token);
            }
            finally { if (token.IsCancellationRequested) Canceled.TrySetResult(); }
        }

        public Task CopyWorkspaceFileAsync(string root, IReadOnlyList<string> from, IReadOnlyList<string> to,
            string sourceName, string copyName, CancellationToken token) =>
            _inner.CopyWorkspaceFileAsync(root, from, to, sourceName, copyName, token);

        public Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string path, CancellationToken token) => _inner.GetEntriesAsync(path, token);
        public Task<string> ReadAllTextAsync(string path, CancellationToken token) => _inner.ReadAllTextAsync(path, token);
        public Task WriteAllTextAsync(string path, string content, CancellationToken token) => _inner.WriteAllTextAsync(path, content, token);
        public Task<WorkspaceFileWriteResult> WriteExistingTextIfUnchangedAsync(string path, string expected, string text, CancellationToken token) =>
            _inner.WriteExistingTextIfUnchangedAsync(path, expected, text, token);
        public Task CreateNewTextAsync(string path, string text, CancellationToken token) => _inner.CreateNewTextAsync(path, text, token);
    }

    [Fact]
    public async Task CrossFolderCopyKeepsBytesAndNeverReplacesAnExistingEntry()
    {
        using var files = new Fixture();
        var bytes = new byte[] { 0, 3, 0xFD, 0x11, 7 };
        await File.WriteAllBytesAsync(files.SourceFile, bytes, Token);
        var service = new WorkspaceFileService();
        await service.CopyWorkspaceFileAsync(files.Root, ["Plans"], ["Archive"], "Deploy.ps1", "Deploy.ps1", Token);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(files.ArchivedFile, Token));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(files.SourceFile, Token));

        await File.WriteAllBytesAsync(files.ArchivedFile, [0xAB], Token);
        await Assert.ThrowsAsync<IOException>(() => service.CopyWorkspaceFileAsync(files.Root, ["Plans"], ["Archive"],
            "Deploy.ps1", "Deploy.ps1", Token));
        Assert.Equal(new byte[] { 0xAB }, await File.ReadAllBytesAsync(files.ArchivedFile, Token));
        Assert.Single(Directory.EnumerateFileSystemEntries(files.Archive));
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(Path.Combine(files.Root, "Alias"), files.Archive);
            File.CreateSymbolicLink(Path.Combine(files.Plans, "Link.ps1"), files.SourceFile);
            await Assert.ThrowsAsync<IOException>(() => service.CopyWorkspaceFileAsync(files.Root, ["Plans"], ["Alias"],
                "Deploy.ps1", "copy.ps1", Token));
            await Assert.ThrowsAsync<IOException>(() => service.CopyWorkspaceFileAsync(files.Root, ["Plans"], ["Archive"],
                "Link.ps1", "copy.ps1", Token));
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KeyboardCutAndPasteKeepsADirtyTabAndBreakpointAfterTheSourceFolderCollapses(bool cutFolder)
    {
        using var files = new Fixture();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        window.Width = 900;
        window.Height = 650;
        window.SetSidebarPaneWidth(180);
        await vm.OpenFolderAsync(files.Root, Token);
        var (tree, bar) = GetExplorer(window);
        var plans = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Plans);
        var destination = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Archive);
        plans.IsExpanded = true;
        await UiTestHost.WaitForAsync(() => plans.ChildrenLoaded);
        var source = Assert.Single(plans.Children, item => item.FullPath == files.SourceFile);
        await vm.OpenDocumentFromPathAsync(files.SourceFile, Token);
        var document = vm.SelectedDocument!;
        document.CaretLine = 1;
        await vm.ToggleBreakpointCommand.ExecuteAsync(null);
        var runspace = Assert.Single(vm.Runspaces);
        var breakpoint = Assert.Single(runspace.Session.GetBreakpointSnapshot(), point => point.IsWorkspaceOwned);
        const string draft = "'Release'\r\n'not saved yet'\r\n";
        document.Text = draft;

        await FocusAsync(tree, vm, cutFolder ? plans : source);
        Press(window, Key.X, PhysicalKey.X, PasteModifier());
        await UiTestHost.WaitForAsync(() => bar.IsEffectivelyVisible);
        Assert.Equal("CUT", vm.ExplorerTransferLabel);
        Assert.Equal(cutFolder ? "Plans" : "Deploy.ps1", vm.ExplorerTransferName);
        Assert.True(File.Exists(files.SourceFile));
        Assert.False(File.Exists(files.ArchivedFile));

        await FocusAsync(tree, vm, plans);
        Press(window, Key.Left, PhysicalKey.ArrowLeft);
        await UiTestHost.WaitForAsync(() => !plans.IsExpanded);
        await FocusAsync(tree, vm, destination);
        Assert.False(destination.ChildrenLoaded);
        var snapshot = cutFolder ? "explorer-cut-folder-180.png" : "explorer-cut-paste-180.png";
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, snapshot, shell.ContentRoot)));
        Press(window, Key.V, PhysicalKey.V, PasteModifier());
        var movedFile = cutFolder ? Path.Combine(files.Archive, "Plans", "Deploy.ps1") : files.ArchivedFile;
        var selected = cutFolder ? Path.GetDirectoryName(movedFile)! : movedFile;
        try
        {
            await UiTestHost.WaitForAsync(() => !bar.IsEffectivelyVisible && vm.SelectedFileExplorerItem?.FullPath == selected);
        }
        catch (TimeoutException error)
        {
            throw new InvalidOperationException($"Cut and paste did not reveal the destination. " +
                $"Status: {vm.StatusText}; selected: {vm.SelectedFileExplorerItem?.FullPath}; moved: {File.Exists(movedFile)}.", error);
        }

        Assert.False(File.Exists(files.SourceFile));
        Assert.Equal(Fixture.Saved, await File.ReadAllTextAsync(movedFile, Token));
        Assert.Same(document, vm.SelectedDocument);
        Assert.Equal(movedFile, document.SourcePath);
        Assert.True(document.IsDirty);
        Assert.Equal(draft, document.Text);
        var moved = Assert.Single(runspace.Session.GetBreakpointSnapshot(), point => point.IsWorkspaceOwned);
        Assert.Equal(breakpoint.Id, moved.Id);
        Assert.Equal(movedFile, moved.Path);
        await UiTestHost.WaitForAsync(() => FindRow(tree, vm.SelectedFileExplorerItem!)?.IsKeyboardFocusWithin == true);
        Assert.True(destination.IsExpanded);
    }

    [AvaloniaFact]
    public async Task RowMenuCopyAndRootPasteUseSavedBytesAndLeaveTheDirtyTabAlone()
    {
        using var files = new Fixture();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        await vm.OpenFolderAsync(files.Root, Token);
        var (tree, bar) = GetExplorer(window);
        var plans = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Plans);
        var archive = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Archive);
        plans.IsExpanded = true;
        await UiTestHost.WaitForAsync(() => plans.ChildrenLoaded);
        var source = Assert.Single(plans.Children, item => item.FullPath == files.SourceFile);
        await vm.OpenDocumentFromPathAsync(files.SourceFile, Token);
        var document = vm.SelectedDocument!;
        document.Text = "'Private draft'";
        var sourceRow = await FocusAsync(tree, vm, source);
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => sourceRow.ContextMenu is { IsOpen: true } menu &&
            menu.Items.OfType<MenuItem>().Any(option => Equals(option.Header, "Copy File") && option.Bounds.Width > 0));
        Click(Assert.Single(sourceRow.ContextMenu!.Items.OfType<MenuItem>(), option => Equals(option.Header, "Copy File")));
        await UiTestHost.WaitForAsync(() => bar.IsEffectivelyVisible && vm.ExplorerTransferLabel == "COPY");

        var rootCopy = Path.Combine(files.Root, "Deploy.ps1");
        Click(UiTestHost.FindRequiredDescendant<Button>(window, "ExplorerPasteRoot"));
        await UiTestHost.WaitForAsync(() => vm.SelectedFileExplorerItem?.FullPath == rootCopy);
        Assert.Equal(Fixture.Saved, await File.ReadAllTextAsync(rootCopy, Token));
        Assert.Same(document, vm.SelectedDocument);
        Assert.Equal(files.SourceFile, document.SourcePath);
        Assert.Equal("'Private draft'", document.Text);
        Assert.True(document.IsDirty);

        await File.WriteAllTextAsync(files.ArchivedFile, "'Existing destination'", Token);
        await FocusAsync(tree, vm, archive);
        Press(window, Key.V, PhysicalKey.V, PasteModifier());
        await UiTestHost.WaitForAsync(() => vm.StatusText.StartsWith("Could not paste Deploy.ps1:", StringComparison.Ordinal));
        Assert.Equal("'Existing destination'", await File.ReadAllTextAsync(files.ArchivedFile, Token));
        Assert.True(bar.IsEffectivelyVisible);
        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.False(bar.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task ReopeningAWorkspaceRetiresTheCapturedTransferAndItsOldDestination()
    {
        using var files = new Fixture();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(files.Root, Token);
        var plans = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Plans);
        var archive = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Archive);
        Assert.True(vm.StageExplorerTransfer(plans, cut: true));
        var stalePaste = Assert.IsType<Func<Task>>(vm.CaptureExplorerPaste(archive));
        await vm.OpenFolderAsync(files.Root, Token);
        await stalePaste();
        Assert.False(vm.HasExplorerTransfer);
        Assert.True(File.Exists(files.SourceFile));
        Assert.False(Directory.Exists(Path.Combine(files.Archive, "Plans")));
    }

    private static (TreeView Tree, Border TransferBar) GetExplorer(MainWindow window) =>
        (UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree"),
            UiTestHost.FindRequiredDescendant<Border>(window, "ExplorerTransferBar"));

    private static TreeViewItem? FindRow(TreeView tree, FileExplorerItemViewModel item) =>
        tree.GetVisualDescendants().OfType<TreeViewItem>()
            .FirstOrDefault(row => ReferenceEquals(row.DataContext, item) && row.IsEffectivelyVisible && row.Bounds.Width > 0);

    private static async Task<TreeViewItem> FocusAsync(TreeView tree, MainWindowViewModel vm, FileExplorerItemViewModel item)
    {
        await UiTestHost.WaitForAsync(() => FindRow(tree, item) is not null);
        var row = FindRow(tree, item)!;
        vm.SelectedFileExplorerItem = item;
        Assert.True(row.Focus());
        return row;
    }

    private static RawInputModifiers PasteModifier() =>
        OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifier = RawInputModifiers.None)
    {
        window.KeyPress(key, modifier, physical, null);
        window.KeyRelease(key, modifier, physical, null);
    }

    private static void Click(Control control)
    {
        var top = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        top.MouseDown(point, MouseButton.Left);
        top.MouseUp(point, MouseButton.Left);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("psa-explorer-transfer-");
        internal const string Saved = "'Release'\r\n";
        internal Fixture()
        {
            Plans = _root.CreateSubdirectory("Plans").FullName;
            Archive = _root.CreateSubdirectory("Archive").FullName;
            File.WriteAllText(SourceFile, Saved);
        }
        internal string Root => _root.FullName;
        internal string Plans { get; }
        internal string Archive { get; }
        internal string SourceFile => Path.Combine(Plans, "Deploy.ps1");
        internal string ArchivedFile => Path.Combine(Archive, "Deploy.ps1");
        public void Dispose() => _root.Delete(recursive: true);
    }
}
