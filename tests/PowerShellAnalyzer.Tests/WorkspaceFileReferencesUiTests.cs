using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceFileReferencesUiTests
{
    [AvaloniaTheory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task ExplorerSearchFindsDraftAndManifestSitesAndRejectsAReplacedTarget(bool replaceTarget, int destination)
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateDirectory(Path.Combine(TestPaths.FindRepoRoot(), "Agentworking", $"file-refs-ui-{Guid.NewGuid():N}"));
        try
        {
            var caller = Path.Combine(root.FullName, "Relay Report.ps1");
            var module = Path.Combine(root.FullName, "RelaySurvey.psm1");
            var manifest = Path.Combine(root.FullName, "RelaySurvey.psd1");
            const string original = "# no on-disk call yet";
            const string draft = "# Report preparation\n$modulePath = Join-Path $PSScriptRoot 'RelaySurvey.psm1'\n" +
                "Import-Module -Name $modulePath -Force\n";
            await File.WriteAllTextAsync(caller, original, token);
            await File.WriteAllTextAsync(module, "throw 'must not load'", token);
            await File.WriteAllTextAsync(manifest, "@{ RootModule = 'RelaySurvey.psm1'; ModuleVersion = '1.0' }", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var (window, vm) = (shell.Window, shell.ViewModel);
            await vm.OpenFolderAsync(root.FullName, token);
            await vm.OpenDocumentFromPathAsync(caller, token);
            var document = vm.SelectedDocument!;
            document.Text = draft;
            var explorer = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
            var moduleItem = Assert.Single(vm.FileExplorerItems, item => item.FullPath == module);
            explorer.SelectedItem = moduleItem;
            await UiTestHost.WaitForAsync(() => explorer.GetVisualDescendants().OfType<TreeViewItem>()
                .Any(row => ReferenceEquals(row.DataContext, moduleItem) && row.IsEffectivelyVisible && row.Bounds.Width > 0));
            var moduleRow = explorer.GetVisualDescendants().OfType<TreeViewItem>().Single(row => ReferenceEquals(row.DataContext, moduleItem));
            Assert.True(moduleRow.Focus());
            Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
            await UiTestHost.WaitForAsync(() => moduleRow.ContextMenu is { IsOpen: true } menu &&
                menu.Items.OfType<MenuItem>().Any(item => item.Name == "ExplorerFindFileReferencesAction" && item.Bounds.Width > 0));
            var action = Assert.Single(moduleRow.ContextMenu!.Items.OfType<MenuItem>(), item => item.Name == "ExplorerFindFileReferencesAction");
            var popup = TopLevel.GetTopLevel(action)!;
            var click = action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), popup)!.Value;
            popup.MouseDown(click, MouseButton.Left);
            popup.MouseUp(click, MouseButton.Left);
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<WorkspaceReferencesWindow>().Any());
            var review = Assert.Single(window.OwnedWindows.OfType<WorkspaceReferencesWindow>());
            var list = review.FindControl<ListBox>("ReferenceList")!;
            await UiTestHost.WaitForAsync(() => list.ItemCount == 2 && list.IsKeyboardFocusWithin);
            Assert.Equal("Find File References", review.Title);
            Assert.Equal(["Import module", "Manifest root"], list.Items.OfType<WorkspaceReference>().Select(entry => entry.Kind));
            Assert.Contains("2 references", review.FindControl<TextBlock>("ReferenceHeading")!.Text, StringComparison.Ordinal);

            if (replaceTarget)
            {
                await File.AppendAllTextAsync(module, "\n# target changed on disk", token);
                Press(review, Key.Enter, PhysicalKey.Enter);
                var status = review.FindControl<TextBlock>("ReferenceStatus")!;
                await UiTestHost.WaitForAsync(() => status.Text?.Contains("target file changed", StringComparison.Ordinal) == true);
                Assert.True(review.IsVisible);
                Assert.Same(document, vm.SelectedDocument);
                review.Close();
            }
            else
            {
                if (destination == 1)
                    Press(review, Key.Down, PhysicalKey.ArrowDown);
                else
                    Assert.True(File.Exists(await UiTestHost.CaptureAsync(review, "explorer-file-references-assigned-path.png", shell.ContentRoot)));
                // The modal may dispose before key-up reaches the tree.
                review.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                await UiTestHost.WaitForAsync(() => !review.IsVisible && vm.SelectedDocument?.SourcePath == (destination == 0 ? caller : manifest));
                var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
                await UiTestHost.WaitForAsync(() => editor.SelectedText == (destination == 0 ? "$modulePath" : "'RelaySurvey.psm1'"));
            }
            Assert.Equal(draft, document.Text);
            Assert.Equal(original, await File.ReadAllTextAsync(caller, token));
            Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
        }
        finally { root.Delete(recursive: true); }
    }

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
