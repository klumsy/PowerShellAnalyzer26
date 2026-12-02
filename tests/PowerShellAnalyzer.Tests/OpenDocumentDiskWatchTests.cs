using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class OpenDocumentDiskWatchTests
{
    [Fact]
    public async Task ComparesDecodedTextAcrossChunksAndDistinguishesMissingAndUnreadable()
    {
        var token = TestContext.Current.CancellationToken;
        var temp = Directory.CreateTempSubdirectory("psa-disk-watch-");
        try
        {
            var path = Path.Combine(temp.FullName, "Signal.ps1");
            var text = new string('a', 9_000) + "\r\nlast line";
            var service = new WorkspaceFileService();
            await File.WriteAllTextAsync(path, text, System.Text.Encoding.Unicode, token);
            Assert.Equal(OpenDocumentDiskState.Matches, await service.ReadOpenDocumentDiskStateAsync(path, text, token));
            Assert.Equal(OpenDocumentDiskState.Changed, await service.ReadOpenDocumentDiskStateAsync(path, text[..^2], token));
            Assert.Equal(OpenDocumentDiskState.Changed, await service.ReadOpenDocumentDiskStateAsync(path, text + "x", token));
            Assert.Equal(OpenDocumentDiskState.Changed, await service.ReadOpenDocumentDiskStateAsync(path, text.Replace("\r\n", "\n"), token));
            Assert.Equal(OpenDocumentDiskState.Unreadable, await service.ReadOpenDocumentDiskStateAsync(temp.FullName, "", token));
            Assert.Equal(OpenDocumentDiskState.Missing, await service.ReadOpenDocumentDiskStateAsync(Path.Combine(temp.FullName, "gone", "Signal.ps1"), "", token));
        }
        finally { temp.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task WatchesDifferentOpenPathsAndOffersReviewAndSaveAsWithoutChangingDrafts()
    {
        var token = TestContext.Current.CancellationToken;
        var temp = Directory.CreateTempSubdirectory("psa-disk-ui-");
        try
        {
            var cleanPath = Path.Combine(temp.FullName, "Station.ps1");
            var shifted = Directory.CreateDirectory(Path.Combine(temp.FullName, "Other"));
            var dirtyPath = Path.Combine(shifted.FullName, "Shift.ps1");
            var recoveredPath = Path.Combine(temp.FullName, "Recovered.ps1");
            var movedPath = Path.Combine(shifted.FullName, "Archive.ps1");
            await File.WriteAllTextAsync(cleanPath, "'saved station'\n", token);
            await File.WriteAllTextAsync(dirtyPath, "'saved shift'\n", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: new SavePicker(recoveredPath));
            var owner = shell.ViewModel;
            var window = shell.Window;
            owner.IsFileExplorerVisible = false;
            await owner.OpenDocumentFromPathAsync(cleanPath, token);
            var clean = owner.SelectedDocument!;
            await owner.OpenDocumentFromPathAsync(dirtyPath, token);
            var dirty = owner.SelectedDocument!;
            const string draft = "# Keep the on-call notes\n'unsaved shift'\n";
            dirty.Text = draft;
            await UiTestHost.WaitForAsync(() => clean.DiskState == OpenDocumentDiskState.Matches &&
                dirty.DiskState == OpenDocumentDiskState.Matches);
            Assert.False(owner.AutoRefreshFileExplorer);

            var replacement = Path.Combine(temp.FullName, "replacement.tmp");
            await File.WriteAllTextAsync(replacement, "'updated by another editor'\n", token);
            File.Move(replacement, cleanPath, overwrite: true);
            File.Move(dirtyPath, movedPath);
            await UiTestHost.WaitForAsync(() => clean.DiskState == OpenDocumentDiskState.Changed &&
                dirty.DiskState == OpenDocumentDiskState.Missing);
            Assert.Equal("'saved station'\n", clean.Text);
            Assert.False(clean.IsDirty);
            Assert.Equal(draft, dirty.Text);
            Assert.True(dirty.IsDirty);
            Assert.True(Find<Button>(window, "SaveMissingDocumentCopy").IsEffectivelyVisible);
            Assert.Contains(window.GetVisualDescendants().OfType<PathIcon>(), icon => icon.Name == "DocumentDiskChangeMark" &&
                ReferenceEquals(icon.DataContext, clean) && icon.IsEffectivelyVisible);

            var changes = await OpenChangesAsync(window);
            var list = changes.FindControl<ListBox>("ExternalDiskList")!;
            Assert.Equal([clean, dirty], list.Items.Cast<DocumentTabViewModel>());
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(changes, "external-file-review.png", shell.ContentRoot)));
            File.Move(movedPath, dirtyPath);
            await UiTestHost.WaitForAsync(() => list.Items.Count == 1 && dirty.DiskState == OpenDocumentDiskState.Matches);
            Assert.Same(clean, list.SelectedItem);
            File.Move(dirtyPath, movedPath);
            await UiTestHost.WaitForAsync(() => list.Items.Count == 2);
            Press(changes, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => !changes.IsVisible && ReferenceEquals(owner.SelectedDocument, clean));
            await UiTestHost.WaitForAsync(() => Find<Button>(window, "ReviewDocumentDiskChange").IsEffectivelyVisible);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "external-file-banner.png", shell.ContentRoot)));
            Raise(Find<Button>(window, "ReviewDocumentDiskChange"));
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<DocumentDiskComparisonWindow>().Any());
            Assert.Single(window.OwnedWindows.OfType<DocumentDiskComparisonWindow>()).Close();
            Assert.Equal("'saved station'\n", clean.Text);

            owner.SelectedDocument = dirty;
            await UiTestHost.WaitForAsync(() => Find<Button>(window, "SaveMissingDocumentCopy").IsEffectivelyVisible);
            Raise(Find<Button>(window, "SaveMissingDocumentCopy"));
            await UiTestHost.WaitForAsync(() => dirty.SourcePath == recoveredPath && dirty.DiskState == OpenDocumentDiskState.Matches);
            Assert.Equal(draft, await File.ReadAllTextAsync(recoveredPath, token));
            Assert.Equal("'saved shift'\n", await File.ReadAllTextAsync(movedPath, token));
            Assert.False(File.Exists(dirtyPath));
            Assert.False(dirty.IsDirty);
            Assert.False(Find<Border>(window, "DocumentDiskChangeBanner").IsEffectivelyVisible);
        }
        finally { temp.Delete(recursive: true); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnInFlightCheckCannotFlagANewPathOrBaseline(bool saveAs)
    {
        var token = TestContext.Current.CancellationToken;
        var temp = Directory.CreateTempSubdirectory("psa-disk-stale-");
        try
        {
            var original = Path.Combine(temp.FullName, "Source.ps1");
            var copy = Path.Combine(temp.FullName, "SavedCopy.ps1");
            await File.WriteAllTextAsync(original, "'baseline'", token);
            var service = new ControlledDiskService();
            await using var shell = await UiTestHost.LaunchMainWindowAsync(
                configureServices: services => services.AddSingleton<IWorkspaceFileService>(service),
                workspacePicker: new SavePicker(copy));
            var owner = shell.ViewModel;
            var window = shell.Window;
            await owner.OpenDocumentFromPathAsync(original, token);
            var tab = owner.SelectedDocument!;
            await UiTestHost.WaitForAsync(() => tab.DiskState == OpenDocumentDiskState.Matches && service.Signal is not null);
            var pending = new TaskCompletionSource<OpenDocumentDiskState>(TaskCreationOptions.RunContinuationsAsynchronously);
            service.NextRead = pending.Task;
            service.Signal!(original);
            await UiTestHost.WaitForAsync(() => service.NextRead is null);
            var sawStale = false;
            tab.PropertyChanged += (_, args) => sawStale |= args.PropertyName == nameof(DocumentTabViewModel.DiskState) &&
                tab.DiskState == OpenDocumentDiskState.Changed;

            tab.Text = "'new baseline'";
            Assert.True(window.FindControl<DocumentAreaView>("DocumentArea")!.FocusActiveEditor());
            Press(window, Key.S, PhysicalKey.S, RawInputModifiers.Control | (saveAs ? RawInputModifiers.Shift : RawInputModifiers.None));
            await UiTestHost.WaitForAsync(() => !tab.IsDirty && tab.LastSavedText == "'new baseline'" &&
                tab.SourcePath == (saveAs ? copy : original));
            pending.SetResult(OpenDocumentDiskState.Changed);
            await UiTestHost.WaitForAsync(() => tab.DiskState == OpenDocumentDiskState.Matches);
            Assert.False(sawStale);
        }
        finally { temp.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task ManualCheckFindsChangesEvenWhenDirectoryNotificationsAreUnavailable()
    {
        var token = TestContext.Current.CancellationToken;
        var temp = Directory.CreateTempSubdirectory("psa-disk-manual-");
        try
        {
            var path = Path.Combine(temp.FullName, "NoNotifications.ps1");
            await File.WriteAllTextAsync(path, "'initial'", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(
                configureServices: services => services.AddSingleton<IWorkspaceFileService>(new ControlledDiskService { CanWatch = false }));
            await shell.ViewModel.OpenDocumentFromPathAsync(path, token);
            var tab = shell.ViewModel.SelectedDocument!;
            await File.WriteAllTextAsync(path, "'changed'", token);
            Assert.Equal(OpenDocumentDiskState.Unchecked, tab.DiskState);
            var changes = await OpenChangesAsync(shell.Window);
            Assert.Same(tab, Assert.Single(changes.FindControl<ListBox>("ExternalDiskList")!.Items));
            Assert.Equal(OpenDocumentDiskState.Changed, tab.DiskState);
            Assert.Equal("'initial'", tab.Text);
            changes.Close();
        }
        finally { temp.Delete(recursive: true); }
    }

    private static async Task<ExternalFileChangesWindow> OpenChangesAsync(Window window)
    {
        window.FindControl<MenuItem>("ExternalFileChangesMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var dialog = Assert.Single(window.OwnedWindows.OfType<ExternalFileChangesWindow>());
        await UiTestHost.WaitForAsync(() => dialog.FindControl<Button>("RefreshExternalDisks")!.IsEnabled);
        return dialog;
    }

    private static T Find<T>(Window window, string name) where T : Control => UiTestHost.FindRequiredDescendant<T>(window, name);
    private static void Raise(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Press(TopLevel window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        if (window.IsVisible) window.KeyRelease(key, modifiers, physical, null);
    }

    private sealed class SavePicker(string path) : IWorkspacePathPicker
    {
        public Task<string?> PickFolderAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickFileAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickSavePathAsync(Window owner, string suggestedName) => Task.FromResult<string?>(path);
    }

    private sealed class ControlledDiskService : IWorkspaceFileService
    {
        private readonly WorkspaceFileService _files = new();
        public bool CanWatch { get; init; } = true;
        public Action<string?>? Signal { get; private set; }
        public Task<OpenDocumentDiskState>? NextRead { get; set; }
        public Task<IDisposable?> WatchOpenDocumentDirectoryAsync(string directoryPath, Action<string?> changed, CancellationToken token)
        {
            if (!CanWatch) return Task.FromResult<IDisposable?>(null);
            Signal = changed;
            return Task.FromResult<IDisposable?>(new Watch());
        }
        public Task<OpenDocumentDiskState> ReadOpenDocumentDiskStateAsync(string filePath, string committedText, CancellationToken token)
        {
            var held = NextRead;
            NextRead = null;
            return held ?? _files.ReadOpenDocumentDiskStateAsync(filePath, committedText, token);
        }
        public Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string directoryPath, CancellationToken token) =>
            _files.GetEntriesAsync(directoryPath, token);
        public Task<string> ReadAllTextAsync(string filePath, CancellationToken token) => _files.ReadAllTextAsync(filePath, token);
        public Task WriteAllTextAsync(string filePath, string content, CancellationToken token) =>
            _files.WriteAllTextAsync(filePath, content, token);
        public Task<WorkspaceFileWriteResult> WriteExistingTextIfUnchangedAsync(string filePath, string expectedText, string content,
            CancellationToken token) => _files.WriteExistingTextIfUnchangedAsync(filePath, expectedText, content, token);
        public Task CreateNewTextAsync(string filePath, string content, CancellationToken token) =>
            _files.CreateNewTextAsync(filePath, content, token);

        private sealed class Watch : IDisposable { public void Dispose() { } }
    }
}
