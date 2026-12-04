using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Abstractions;

namespace PowerShellAnalyzer.Tests;

public sealed partial class DirtyDocumentUiTests
{
    [AvaloniaFact]
    public async Task TabMenuRevealsAFileCreatedInAnEmptyFolderWithoutSwitchingTabs()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-explorer-reveal-");
        try
        {
            var surveys = root.CreateSubdirectory("Surveys");
            var archive = root.CreateSubdirectory("Archive");
            await File.WriteAllTextAsync(Path.Combine(archive.FullName, "old-report.ps1"), "'archived'", token);
            var editorFile = Path.Combine(root.FullName, "field-notes.ps1");
            await File.WriteAllTextAsync(editorFile, "# Field notes\n$station = 'Harbor'", token);

            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            var window = shell.Window;
            window.Width = 1040;
            window.Height = 640;
            await vm.OpenFolderAsync(root.FullName, token);
            var cachedArchive = vm.FileExplorerItems.Single(item => item.Name == "Archive");
            var cachedSurveys = vm.FileExplorerItems.Single(item => item.Name == "Surveys");
            Assert.False(vm.AutoRefreshFileExplorer);
            Assert.Equal(FileExplorerLoadState.Empty, cachedSurveys.LoadState);

            var additions = surveys.CreateSubdirectory("North").CreateSubdirectory("Field work");
            var report = Path.Combine(additions.FullName, "harbor-report.ps1");
            await File.WriteAllTextAsync(report, "throw 'should never run'", token);
            await vm.OpenDocumentFromPathAsync(report, token);
            var reportTab = vm.SelectedDocument!;
            await vm.OpenDocumentFromPathAsync(editorFile, token);
            var active = vm.SelectedDocument!;
            active.Text += "\n# Unsaved station note";
            Assert.Empty(cachedSurveys.Children);
            vm.IsFileExplorerVisible = false;

            var tabs = UiTestHost.FindRequiredDescendant<TabControl>(window, "DocumentTabs");
            TabItem? targetTab = null;
            await UiTestHost.WaitForAsync(() => (targetTab = tabs.GetVisualDescendants().OfType<TabItem>()
                .FirstOrDefault(tab => ReferenceEquals(tab.DataContext, reportTab) && tab.Bounds.Width > 0)) is not null);
            var title = UiTestHost.FindRequiredDescendant<Control>(targetTab!, "DocumentTabTitle");
            var point = title.TranslatePoint(title.Bounds.Center - title.Bounds.Position, window)!.Value;
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            await UiTestHost.WaitForAsync(() => targetTab!.ContextMenu is { IsOpen: true });
            var reveal = targetTab!.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Reveal in Explorer"));
            await UiTestHost.WaitForAsync(() => reveal.Bounds.Width > 0);
            Assert.True(reveal.IsEnabled);
            var popup = TopLevel.GetTopLevel(reveal)!;
            var click = reveal.TranslatePoint(reveal.Bounds.Center - reveal.Bounds.Position, popup)!.Value;
            popup.MouseDown(click, MouseButton.Left);
            popup.MouseUp(click, MouseButton.Left);

            await UiTestHost.WaitForAsync(() => vm.SelectedFileExplorerItem?.FullPath == report);
            Assert.Same(active, vm.SelectedDocument);
            Assert.True(active.IsDirty);
            Assert.True(vm.IsFileExplorerVisible);
            Assert.Same(cachedArchive, vm.FileExplorerItems.Single(item => item.Name == "Archive"));
            Assert.Equal(FileExplorerLoadState.NotLoaded, cachedArchive.LoadState);
            Assert.Same(cachedSurveys, vm.FileExplorerItems.Single(item => item.Name == "Surveys"));
            Assert.True(cachedSurveys.IsExpanded);
            var north = Assert.Single(cachedSurveys.Children);
            Assert.True(north.IsExpanded);
            var fieldWork = Assert.Single(north.Children);
            Assert.True(fieldWork.IsExpanded);
            Assert.Same(vm.SelectedFileExplorerItem, Assert.Single(fieldWork.Children));
            Assert.Equal("# Field notes\n$station = 'Harbor'", await File.ReadAllTextAsync(editorFile, token));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-reveal-new-on-disk.png", shell.ContentRoot)));
        }
        finally { root.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task RevealingMissingRowsDoesNotPublishAHiddenOrIncompleteRoute()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-explorer-hidden-reveal-");
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            await vm.OpenFolderAsync(root.FullName, token);
            vm.HideExplorerBuildFolders = true;
            vm.IsFileExplorerVisible = false;
            var added = root.CreateSubdirectory("Projects").CreateSubdirectory("obj");
            var path = Path.Combine(added.FullName, "output.ps1");
            await File.WriteAllTextAsync(path, "'output'", token);
            await vm.OpenDocumentFromPathAsync(path, token);
            var doc = vm.SelectedDocument!;

            await vm.RevealDocumentInExplorerAsync(doc);
            Assert.Equal(MainWindowViewModel.ExplorerEntryHiddenMessage, vm.StatusText);
            Assert.Empty(vm.FileExplorerItems);
            Assert.False(vm.IsFileExplorerVisible);

            vm.HideExplorerBuildFolders = false;
            File.Delete(path);
            await vm.RevealDocumentInExplorerAsync(doc);
            Assert.Contains("Could not find output.ps1", vm.StatusText, StringComparison.Ordinal);
            Assert.Empty(vm.FileExplorerItems);
            Assert.False(vm.IsFileExplorerVisible);
            Assert.Same(doc, vm.SelectedDocument);
        }
        finally { root.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task ANewerExplorerSelectionRetiresPendingPathRepair()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-explorer-reveal-race-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "first.ps1"), "'same'", token);
            var files = new DelayedExplorerRestoreFiles();
            await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
                services.AddSingleton<IWorkspaceFileService>(files));
            var vm = shell.ViewModel;
            await vm.OpenFolderAsync(root.FullName, token);
            var existing = Assert.Single(vm.FileExplorerItems);
            var path = Path.Combine(root.FullName, "new.ps1");
            await File.WriteAllTextAsync(path, "'new on disk'", token);
            await vm.OpenDocumentFromPathAsync(path, token);
            var doc = vm.SelectedDocument!;
            var pending = vm.RevealDocumentInExplorerAsync(doc);
            await files.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            vm.SelectedFileExplorerItem = existing;
            files.Release.TrySetResult();
            await pending;
            Assert.Same(existing, vm.SelectedFileExplorerItem);
            Assert.Same(existing, Assert.Single(vm.FileExplorerItems));

            await vm.RevealDocumentInExplorerAsync(doc);
            Assert.Equal(path, vm.SelectedFileExplorerItem?.FullPath);
            Assert.Same(existing, vm.FileExplorerItems.Single(item => item.Name == "first.ps1"));
        }
        finally { root.Delete(recursive: true); }
    }
}
