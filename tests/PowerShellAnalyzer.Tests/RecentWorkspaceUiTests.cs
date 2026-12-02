using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class RecentWorkspaceUiTests
{
    [AvaloniaFact]
    public async Task FileMenuFiltersRecentPathsAndKeepsDirtyTabsWhenSwitchingFolders()
    {
        using var workspace = new Workspace();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(workspace.FieldNotes);
        await vm.OpenDocumentFromPathAsync(workspace.Checks);
        var document = vm.SelectedDocument!;
        document.Text = "# unsaved changes";
        await vm.OpenFolderAsync(workspace.Operations);
        await vm.OpenDocumentFromPathAsync(workspace.Report);
        await vm.CloseSelectedDocumentCommand.ExecuteAsync(null);
        File.Delete(workspace.Report);

        var dialog = await OpenRecentAsync(shell.Window);
        var results = dialog.FindControl<ListBox>("RecentResults")!;
        Assert.Equal(new[] { workspace.Report, workspace.Operations, workspace.Checks, workspace.FieldNotes },
            results.Items.Cast<RecentWorkspaceRow>().Select(row => row.Path));
        await UiTestHost.CaptureAsync(dialog, "recent-workspace-files-and-folders.png", shell.ContentRoot);

        Press(dialog, Key.Enter, PhysicalKey.Enter);
        var status = dialog.FindControl<TextBlock>("RecentStatus")!;
        await UiTestHost.WaitForAsync(() => status.Text?.StartsWith("Could not open") == true);
        Assert.True(dialog.IsVisible);
        Assert.Equal(workspace.Operations, vm.WorkspaceFolderPath);
        Click(dialog, dialog.FindControl<Button>("ForgetRecentButton")!);
        Assert.False(vm.ReopenClosedEditorCommand.CanExecute(null));
        Assert.Equal(3, results.ItemCount);

        dialog.KeyTextInput("field-notes");
        await UiTestHost.WaitForAsync(() => results.ItemCount == 2);
        Press(dialog, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(workspace.FieldNotes, Assert.IsType<RecentWorkspaceRow>(results.SelectedItem).Path);
        Press(dialog, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.WorkspaceFolderPath == workspace.FieldNotes);
        Assert.Contains(document, vm.Documents);
        Assert.True(document.IsDirty);
        Assert.Equal("# unsaved changes", document.Text);

        dialog = await OpenRecentAsync(shell.Window);
        results = dialog.FindControl<ListBox>("RecentResults")!;
        Assert.Equal(workspace.FieldNotes, Assert.IsType<RecentWorkspaceRow>(results.Items[0]).Path);
        dialog.KeyTextInput("checks.ps1");
        await UiTestHost.WaitForAsync(() => results.ItemCount == 1);
        Press(dialog, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && ReferenceEquals(vm.SelectedDocument, document));
        Assert.Single(vm.Documents, tab => tab.SourcePath == document.SourcePath);
        Assert.Equal("# unsaved changes", document.Text);
    }

    [AvaloniaFact]
    public async Task ReopenShortcutReadsDiskAndRestoresClampedCaretAfterDiscard()
    {
        using var workspace = new Workspace();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        await vm.OpenDocumentFromPathAsync(workspace.Checks);
        var document = vm.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
        document.Text = "# one\r\n# two\r\n# never restore this";
        var previousCaret = document.Text.IndexOf("restore", StringComparison.Ordinal);
        editor.CaretOffset = previousCaret;
        Assert.Equal((3, 9), (document.CaretLine, document.CaretColumn));
        Assert.True(editor.TextArea.Focus());
        Press(shell.Window, Key.W, PhysicalKey.W, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => shell.Window.OwnedWindows.Any(window => window.IsVisible &&
            window.FindControl<Button>("DiscardChangesButton") is not null));
        var confirmation = shell.Window.OwnedWindows.Single(window => window.IsVisible &&
            window.FindControl<Button>("DiscardChangesButton") is not null);
        Click(confirmation, confirmation.FindControl<Button>("DiscardChangesButton")!);
        await UiTestHost.WaitForAsync(() => vm.ReopenClosedEditorCommand.CanExecute(null));
        Assert.DoesNotContain(document, vm.Documents);
        var other = vm.SelectedDocument;
        const string changedOnDisk = "# changed\r\n# ok";
        File.WriteAllText(workspace.Checks, changedOnDisk);

        Press(shell.Window, Key.T, PhysicalKey.T, RawInputModifiers.Meta | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.SourcePath == workspace.Checks &&
            editor.CaretOffset == changedOnDisk.Length && editor.TextArea.IsFocused);
        var reopened = vm.SelectedDocument!;
        Assert.NotSame(document, reopened);
        Assert.False(reopened.IsDirty);
        Assert.Equal(changedOnDisk, reopened.Text);
        Assert.Equal((2, 5), (reopened.CaretLine, reopened.CaretColumn));
        Assert.False(vm.ReopenClosedEditorCommand.CanExecute(null));
        Assert.NotSame(other, reopened);
    }

    [AvaloniaFact]
    public async Task PathHistorySurvivesRestartButClosedEditorStackDoesNot()
    {
        using var workspace = new Workspace();
        var profile = Directory.CreateDirectory(Path.Combine(workspace.Root.FullName, "profile")).FullName;
        await using (var shell = await UiTestHost.LaunchMainWindowAsync(profile,
            workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled))
        {
            await shell.ViewModel.OpenFolderAsync(workspace.Operations);
            await shell.ViewModel.OpenDocumentFromPathAsync(workspace.Report);
            await shell.ViewModel.CloseSelectedDocumentCommand.ExecuteAsync(null);
            Assert.True(shell.ViewModel.ReopenClosedEditorCommand.CanExecute(null));
        }

        var store = new JsonRecentWorkspaceStore();
        var history = await store.LoadAsync(profile, TestContext.Current.CancellationToken);
        Assert.Equal(new[] { workspace.Report, workspace.Operations }, history.Select(row => row.Path));
        var persisted = Path.Combine(profile, "recent-workspace.json");
        Assert.DoesNotContain("readiness = ", File.ReadAllText(persisted));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(persisted));

        await using (var shell = await UiTestHost.LaunchMainWindowAsync(profile,
            workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled))
        {
            var dialog = await OpenRecentAsync(shell.Window);
            var results = dialog.FindControl<ListBox>("RecentResults")!;
            await UiTestHost.WaitForAsync(() => results.ItemCount == 2);
            Assert.False(shell.ViewModel.ReopenClosedEditorCommand.CanExecute(null));
            Click(dialog, dialog.FindControl<Button>("ClearRecentButton")!);
            Assert.Equal(0, results.ItemCount);
            Assert.False(dialog.FindControl<Button>("OpenRecentButton")!.IsEnabled);
            Press(dialog, Key.Escape, PhysicalKey.Escape);
        }

        Assert.Empty(await store.LoadAsync(profile, TestContext.Current.CancellationToken));
    }

    private static async Task<RecentWorkspaceWindow> OpenRecentAsync(Window window)
    {
        var menu = window.FindControl<MenuItem>("FileMenu")!;
        var item = window.FindControl<MenuItem>("RecentWorkspaceMenuItem")!;
        Click(window, menu);
        await UiTestHost.WaitForAsync(() => menu.IsSubMenuOpen && item.IsEffectivelyVisible && item.Bounds.Width > 0);
        Click(TopLevel.GetTopLevel(item)!, item);
        RecentWorkspaceWindow? dialog = null;
        await UiTestHost.WaitForAsync(() =>
        {
            dialog = window.OwnedWindows.OfType<RecentWorkspaceWindow>().SingleOrDefault();
            return dialog is { IsVisible: true } && dialog.FindControl<TextBox>("RecentQuery") is { IsFocused: true };
        });
        return dialog!;
    }

    private static void Click(TopLevel root, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
    }

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        if (window.IsVisible) window.KeyRelease(key, modifiers, physical, null);
    }

    private sealed class Workspace : IDisposable
    {
        public Workspace()
        {
            Directory.CreateDirectory(FieldNotes);
            Directory.CreateDirectory(Operations);
            File.WriteAllText(Checks, "# verify the workspace");
            File.WriteAllText(Report, "$readiness = 96");
        }

        public DirectoryInfo Root { get; } = Directory.CreateTempSubdirectory("psa-recent-");
        public string FieldNotes => Path.Combine(Root.FullName, "field-notes");
        public string Operations => Path.Combine(Root.FullName, "operations");
        public string Checks => Path.Combine(FieldNotes, "checks.ps1");
        public string Report => Path.Combine(Operations, "readiness-report.ps1");
        public void Dispose() => Root.Delete(recursive: true);
    }
}
