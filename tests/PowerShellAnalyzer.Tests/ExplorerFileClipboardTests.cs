using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerFileClipboardTests
{
    [AvaloniaFact]
    public async Task CopiesMixedSelectionAsNativeFileItemsWithoutSavingOrChangingTheStagedTransfer()
    {
        using var files = new Files();
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var clipboard = window.Clipboard!;
        try
        {
            await vm.OpenFolderAsync(files.Root, token);
            await vm.OpenDocumentFromPathAsync(files.Script, token);
            var draft = vm.SelectedDocument!;
            draft.Text += "\n# unsaved";
            var folder = vm.FileExplorerItems.Single(item => item.FullPath == files.Folder);
            var script = vm.FileExplorerItems.Single(item => item.FullPath == files.Script);
            folder.IsExpanded = true;
            var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
            TreeViewItem? Row(FileExplorerItemViewModel item) => tree.GetVisualDescendants().OfType<TreeViewItem>()
                .FirstOrDefault(row => ReferenceEquals(row.DataContext, item) && row.IsEffectivelyVisible);
            await UiTestHost.WaitForAsync(() => folder.ChildrenLoaded && Row(folder)?.Bounds.Height > 0 && Row(script)?.Bounds.Height > 0);
            Assert.True(vm.StageExplorerTransfer(script, cut: true));
            tree.SelectedItem = folder;
            Assert.True(Row(folder)!.Focus());
            tree.SelectedItems.Add(folder.Children.Single(item => !item.IsPlaceholder));
            tree.SelectedItems.Add(script);
            await UiTestHost.WaitForAsync(() => tree.SelectedItems.Count == 3 &&
                UiTestHost.FindRequiredDescendant<TextBlock>(window, "ExplorerHeading").Text == "3 selected");
            Press(Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
            await UiTestHost.WaitForAsync(() => Row(folder)?.ContextMenu?.IsOpen == true);
            var menu = Row(folder)!.ContextMenu!;
            var action = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Copy Items to System Clipboard"));
            await UiTestHost.WaitForAsync(() => action.Bounds.Height > 0);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(TopLevel.GetTopLevel(menu) ?? window,
                "explorer-system-file-clipboard-menu.png", shell.ContentRoot)));
            Press(Key.Escape, PhysicalKey.Escape, RawInputModifiers.None);
            await UiTestHost.WaitForAsync(() => !menu.IsOpen);
            Assert.True(Row(folder)!.Focus());
            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            Press(Key.C, PhysicalKey.C, primary | RawInputModifiers.Alt);
            await UiTestHost.WaitForAsync(() => vm.StatusText == "Copied 2 items to the system clipboard.");
            var payload = Assert.IsType<IStorageItem[]>(await clipboard.TryGetFilesAsync());
            Assert.Collection(payload,
                item => Assert.Equal(files.Folder, Path.TrimEndingDirectorySeparator(Assert.IsAssignableFrom<IStorageFolder>(item).TryGetLocalPath()!)),
                item => Assert.Equal(files.Script, Assert.IsAssignableFrom<IStorageFile>(item).TryGetLocalPath()));
            Assert.Null(await clipboard.TryGetTextAsync());
            Assert.True(vm.HasExplorerCut);
            Assert.Same(draft, vm.SelectedDocument);
            Assert.True(draft.IsDirty);
            Assert.Equal(Files.Saved, await File.ReadAllTextAsync(files.Script, token));
            Assert.Equal(3, tree.SelectedItems.Count);
        }
        finally { await clipboard.ClearAsync(); }

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }

    [AvaloniaFact]
    public async Task MissingItemAndRetiredWorkspaceCannotReplaceTheClipboard()
    {
        using var files = new Files();
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var clipboard = window.Clipboard!;
        try
        {
            await vm.OpenFolderAsync(files.Root, token);
            var script = vm.FileExplorerItems.Single(item => item.FullPath == files.Script);
            var folder = vm.FileExplorerItems.Single(item => item.FullPath == files.Folder);
            var captured = Assert.IsType<ExplorerClipboardExport>(vm.CaptureExplorerClipboardExport([folder, script], () => true));
            await clipboard.SetTextAsync("do not replace");
            File.Delete(files.Script);
            await window.PublishExplorerFilesAsync(vm, captured);
            Assert.Contains("Could not copy clipboard files", vm.StatusText, StringComparison.Ordinal);
            Assert.Equal("do not replace", await clipboard.TryGetTextAsync());

            var verifier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = window.PublishExplorerFilesAsync(vm, captured with
            {
                VerifyPathsAsync = () =>
                {
                    entered.TrySetResult();
                    return verifier.Task;
                }
            });
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
                await vm.OpenFolderAsync(files.Peer, token);
            }
            finally { verifier.TrySetResult(); }
            await pending.WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.Equal("do not replace", await clipboard.TryGetTextAsync());
            Assert.Null(await clipboard.TryGetFilesAsync());
        }
        finally { await clipboard.ClearAsync(); }
    }

    private sealed class Files : IDisposable
    {
        private readonly DirectoryInfo _scratch = Directory.CreateTempSubdirectory("psa-file-clipboard-");
        internal const string Saved = "Write-Output 'relay status'";
        internal string Root { get; }
        internal string Peer { get; }
        internal string Folder { get; }
        internal string Script { get; }

        internal Files()
        {
            Root = _scratch.CreateSubdirectory("Selected workspace").FullName;
            Peer = _scratch.CreateSubdirectory("Different workspace").FullName;
            Folder = Directory.CreateDirectory(Path.Combine(Root, "Layout pack")).FullName;
            Script = Path.Combine(Root, "Relay [north].ps1");
            File.WriteAllText(Script, Saved);
            File.WriteAllText(Path.Combine(Folder, "Settings.psd1"), "@{ Mode = 'Day' }");
        }

        public void Dispose() => _scratch.Delete(recursive: true);
    }
}
