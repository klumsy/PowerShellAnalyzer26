using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerRunspaceLocationUiTests
{
    [AvaloniaFact]
    public async Task ExplorerFolderControlsRelativeCompletionAndThePaletteRevealsTheSameFolder()
    {
        using var files = new WorkspaceDirectory();
        var token = TestContext.Current.CancellationToken;
        var parent = Directory.CreateDirectory(Path.Combine(files.Root, "Survey"));
        var directory = parent.CreateSubdirectory("Relay [north]'");
        var module = Path.Combine(directory.FullName, "Readings.psm1");
        await File.WriteAllTextAsync(module, """
            function Get-PsaWorkingRelay {
                param([ValidateSet('North Beacon','South Pier')][string]$Station)
                throw 'Completion must not invoke this function.'
            }
            """, token);
        var caller = Path.Combine(files.Root, "Report.ps1");
        await File.WriteAllTextAsync(caller, "# preserved on disk", token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = 1190;
        window.Height = 785;
        var original = owner.SelectedRunspace!;
        await owner.NewRunspaceCommand.ExecuteAsync(null);
        var peer = owner.SelectedRunspace!;
        var peerLocation = peer.CurrentLocationPath;
        owner.SelectedRunspace = original;
        original.CommandText = "'preserve my REPL draft'";
        await owner.OpenFolderAsync(files.Root, token);
        await owner.OpenDocumentFromPathAsync(caller, token);
        var document = owner.SelectedDocument!;
        const string prefix = "Import-Module './Readings.psm1'\nGet-PsaWorkingRelay -Station ";
        const string suffix = " # saved separately";
        document.Text = prefix + "NorTypo" + suffix;
        var ancestor = Assert.Single(owner.FileExplorerItems, item => item.FullPath == parent.FullName);
        ancestor.IsExpanded = true;
        await UiTestHost.WaitForAsync(() => ancestor.ChildrenLoaded);
        var folder = Assert.Single(ancestor.Children, item => item.FullPath == directory.FullName);
        folder.IsExpanded = true;
        await UiTestHost.WaitForAsync(() => folder.ChildrenLoaded);
        var moduleItem = Assert.Single(folder.Children, item => item.FullPath == module);
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
        tree.SelectedItem = moduleItem;
        TreeViewItem? Row() => tree.GetVisualDescendants().OfType<TreeViewItem>()
            .FirstOrDefault(row => ReferenceEquals(row.DataContext, moduleItem) && row.Bounds.Width > 0 && row.IsEffectivelyVisible);
        await UiTestHost.WaitForAsync(() => Row() is not null);
        var moduleRow = Row()!;
        Assert.True(moduleRow.Focus());
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => moduleRow.ContextMenu is { IsOpen: true } menu &&
            menu.Items.OfType<MenuItem>().Any(item => item.Name == "ExplorerUseRunspaceLocationAction" && item.Bounds.Width > 0));
        var action = Assert.Single(moduleRow.ContextMenu!.Items.OfType<MenuItem>(), item => item.Name == "ExplorerUseRunspaceLocationAction");
        Assert.Equal("Use Containing Folder in Runspace", action.Header);
        Click(action);
        await UiTestHost.WaitForAsync(() => owner.StatusText.StartsWith("Location set to", StringComparison.Ordinal) &&
            original.CurrentLocationPath?.EndsWith(directory.Name, StringComparison.Ordinal) == true);
        Assert.Equal(directory.FullName, await ReadLocationAsync(original, token));
        Assert.Equal(peerLocation, peer.CurrentLocationPath);
        Assert.Same(document, owner.SelectedDocument);
        Assert.Same(moduleItem, owner.SelectedFileExplorerItem);
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        document.CaretOffset = prefix.Length + 3;
        Assert.True(editor.FocusEditor());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => editor.VisibleCompletionItems.Contains("'North Beacon'"));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => document.Text == prefix + "'North Beacon'" + suffix);

        ancestor.IsExpanded = false;
        tree.SelectedItem = ancestor;
        await InvokePaletteAsync("reveal runspace location", "Reveal Runspace Location in Explorer");
        await UiTestHost.WaitForAsync(() => ancestor.IsExpanded && ReferenceEquals(tree.SelectedItem, folder));
        Assert.Same(document, owner.SelectedDocument);
        Assert.Equal("'preserve my REPL draft'", original.CommandText);
        Assert.DoesNotContain(original.TranscriptBlocks, block => block.HasCommandText);
        Assert.DoesNotContain(peer.TranscriptBlocks, block => block.HasCommandText);
        Assert.Equal("# preserved on disk", await File.ReadAllTextAsync(caller, token));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-runspace-location.png", shell.ContentRoot)));

        await InvokePaletteAsync("use workspace folder in runspace", "Use Workspace Folder in Runspace");
        await UiTestHost.WaitForAsync(() => original.CurrentLocationPath?.EndsWith(files.Root, StringComparison.Ordinal) == true);
        Assert.Equal(files.Root, await ReadLocationAsync(original, token));
        await InvokePaletteAsync("reveal runspace location", "Reveal Runspace Location in Explorer");
        await UiTestHost.WaitForAsync(() => owner.StatusText.Contains("workspace root", StringComparison.Ordinal));
        Assert.Null(owner.SelectedFileExplorerItem);
        Assert.Same(document, owner.SelectedDocument);

        async Task InvokePaletteAsync(string query, string title)
        {
            window.FindControl<MenuItem>("CommandPaletteMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<CommandPaletteWindow>().Any(palette => palette.IsVisible));
            var palette = Assert.Single(window.OwnedWindows.OfType<CommandPaletteWindow>(), item => item.IsVisible);
            palette.KeyTextInput(query);
            var model = Assert.IsType<CommandPaletteViewModel>(palette.DataContext);
            Assert.Equal(title, model.Selected?.Title);
            Assert.True(model.CanRun);
            palette.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await UiTestHost.WaitForAsync(() => !palette.IsVisible);
        }
    }

    [AvaloniaFact]
    public async Task AStaleFolderActionCannotChangeAnotherRunspaceOrUseAMissingDirectory()
    {
        using var files = new WorkspaceDirectory();
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateDirectory(Path.Combine(files.Root, "Survey"));
        var alternative = Directory.CreateDirectory(Path.Combine(files.Root, "Other"));
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var owner = shell.ViewModel;
        var original = owner.SelectedRunspace!;
        await owner.OpenFolderAsync(files.Root, token);
        var location = await ReadLocationAsync(original, token);
        var item = Assert.Single(owner.FileExplorerItems, row => row.FullPath == folder.FullName);
        var stale = Assert.IsType<Func<Task>>(owner.CaptureExplorerRunspaceLocation(item));
        await owner.NewRunspaceCommand.ExecuteAsync(null);
        var peer = owner.SelectedRunspace!;
        var peerLocation = await ReadLocationAsync(peer, token);
        await stale();
        Assert.Equal(peerLocation, await ReadLocationAsync(peer, token));
        Assert.Equal(location, await ReadLocationAsync(original, token));

        owner.SelectedRunspace = original;
        var missing = Assert.IsType<Func<Task>>(owner.CaptureExplorerRunspaceLocation(item));
        folder.MoveTo(Path.Combine(alternative.FullName, "Moved"));
        await missing();
        Assert.Equal(location, await ReadLocationAsync(original, token));
        Assert.Contains("Workspace folder unavailable", owner.StatusText, StringComparison.Ordinal);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RevealDoesNotOpenAnotherWorkspaceForNonFileSystemOrOutsideLocations(bool environmentProvider)
    {
        using var files = new WorkspaceDirectory();
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateDirectory(Path.Combine(files.Root, "Survey"));
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var owner = shell.ViewModel;
        await owner.OpenFolderAsync(files.Root, token);
        var runspace = owner.SelectedRunspace!;
        var document = owner.SelectedDocument;
        var selected = Assert.Single(owner.FileExplorerItems, row => row.FullPath == folder.FullName);
        owner.SelectedFileExplorerItem = selected;
        var context = Assert.IsAssignableFrom<ProviderLocationContext>(runspace.Session.CaptureProviderLocationContext());
        var destination = environmentProvider ? "Env:" : @"Microsoft.PowerShell.Core\FileSystem::" + Path.GetDirectoryName(files.Root);
        Assert.Null((await runspace.Session.TrySetProviderLocationAsync(context, destination, token)).Error);

        await owner.RevealRunspaceLocationInExplorerAsync();

        Assert.Contains(environmentProvider ? "not at an available FileSystem location" : "outside the current workspace",
            owner.StatusText, StringComparison.Ordinal);
        Assert.Equal(files.Root, owner.WorkspaceFolderPath);
        Assert.Same(selected, owner.SelectedFileExplorerItem);
        Assert.Same(document, owner.SelectedDocument);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    private static async Task<string?> ReadLocationAsync(RunspaceTabViewModel runspace, CancellationToken token) =>
        await runspace.Session.TryGetFileSystemLocationAsync(
            Assert.IsAssignableFrom<ProviderLocationContext>(runspace.Session.CaptureProviderLocationContext()), token);

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }

    private static void Click(Control control)
    {
        var host = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, host)!.Value;
        host.MouseDown(point, MouseButton.Left);
        host.MouseUp(point, MouseButton.Left);
    }

    private sealed class WorkspaceDirectory : IDisposable
    {
        public string Root { get; } = Directory.CreateDirectory(Path.Combine(TestPaths.FindRepoRoot(), "Agentworking",
            $"explorer-location-{Guid.NewGuid():N}")).FullName;

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
