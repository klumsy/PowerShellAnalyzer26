using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerProblemsUiTests
{
    [AvaloniaFact]
    public async Task CurrentDraftIssuesBadgeTheFileAndItsCollapsedFolderWithoutHidingTheDirtyMarker()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-explorer-badge-");
        try
        {
            var folder = root.CreateSubdirectory("Field operations");
            var file = Path.Combine(folder.FullName, "Read-RelayTelemetry.ps1");
            await File.WriteAllTextAsync(file, "'healthy saved source'", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var owner = shell.ViewModel;
            var window = shell.Window;
            window.Width = 840;
            window.Height = 630;
            owner.AutoParse = false;
            await owner.OpenFolderAsync(root.FullName, token);
            await owner.OpenDocumentFromPathAsync(file, token);
            var document = owner.SelectedDocument!;
            document.Text = "# Draft telemetry check\nWrite-Output @";
            await owner.ParseDocumentCommand.ExecuteAsync(null);
            var folderItem = Assert.Single(owner.FileExplorerItems);
            Assert.False(folderItem.IsExpanded);
            await UiTestHost.WaitForAsync(() => Badge(Row(window, folderItem)) is { IsEffectivelyVisible: true });
            Assert.Equal(1, folderItem.ParseIssueCount);
            folderItem.IsExpanded = true;
            await UiTestHost.WaitForAsync(() => folderItem.ChildrenLoaded &&
                folderItem.Children.FirstOrDefault(child => child.FullPath == file) is { } item && Badge(Row(window, item)) is { IsEffectivelyVisible: true });
            var fileItem = Assert.Single(folderItem.Children);
            var fileRow = Row(window, fileItem)!;
            var badge = Badge(fileRow)!;
            var badgeText = UiTestHost.FindRequiredDescendant<TextBlock>(badge);
            var dirty = fileRow.GetVisualDescendants().OfType<TextBlock>()
                .Single(text => AutomationProperties.GetName(text) == "Unsaved changes");
            Assert.True(dirty.IsEffectivelyVisible);
            Assert.Equal("1", badgeText.Text);
            Assert.Equal("1 current parse issue in the open file", AutomationProperties.GetName(badgeText));
            Assert.True(Right(badge, fileRow) <= dirty.TranslatePoint(default, fileRow)!.Value.X);
            Assert.True(Right(dirty, fileRow) <= fileRow.Bounds.Width + 0.5);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-live-problem-badges.png", shell.ContentRoot)));

            document.Text = "'valid unsaved correction'";
            await UiTestHost.WaitForAsync(() => !badge.IsEffectivelyVisible && folderItem.ParseIssueCount == 0);
            Assert.True(fileItem.IsDirty);
            Assert.True(dirty.IsEffectivelyVisible);
        }
        finally { root.Delete(recursive: true); }
    }

    [AvaloniaTheory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task ExplorerChecksOnlyTheRequestedScopeAndRequiresUnchangedClosedSource(bool folderScope, bool changed)
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-explorer-syntax-");
        try
        {
            var relay = root.CreateSubdirectory("North relay");
            var file = Path.Combine(relay.FullName, "Probe.ps1");
            var other = Path.Combine(relay.FullName, "Report.ps1");
            var sibling = Path.Combine(root.CreateSubdirectory("North relay copy").FullName, "Probe.ps1");
            var marker = Path.Combine(root.FullName, "should-not-run");
            const string text = "using module '../Relay.psm1'\n#region Read\nWrite-Output @\n#endregion\n";
            await File.WriteAllTextAsync(file, text, token);
            await File.WriteAllTextAsync(other, "Write-Output @", token);
            await File.WriteAllTextAsync(sibling, "Write-Output @", token);
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "Relay.psm1"),
                $"[IO.File]::WriteAllText('{marker.Replace("'", "''", StringComparison.Ordinal)}', 'loaded')", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var owner = shell.ViewModel;
            var window = shell.Window;
            owner.AutoParse = false;
            await owner.OpenFolderAsync(root.FullName, token);
            var origin = owner.SelectedDocument;
            var folder = owner.FileExplorerItems.Single(item => item.FullPath == relay.FullName);
            FileExplorerItemViewModel item = folder;
            if (!folderScope)
            {
                folder.IsExpanded = true;
                await UiTestHost.WaitForAsync(() => folder.ChildrenLoaded);
                item = folder.Children.Single(child => child.FullPath == file);
            }

            await UiTestHost.WaitForAsync(() => Row(window, item) is { IsEffectivelyVisible: true, Bounds.Width: > 0 });
            var row = Row(window, item)!;
            Assert.True(row.Focus(NavigationMethod.Directional));
            window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            window.KeyRelease(Key.F10, RawInputModifiers.None, PhysicalKey.F10, null);
            await UiTestHost.WaitForAsync(() => row.ContextMenu?.IsOpen == true);
            var action = Assert.Single(row.ContextMenu!.Items.OfType<MenuItem>(), choice => Equals(choice.Header, "Check Syntax..."));
            await UiTestHost.WaitForAsync(() => action.Bounds.Width > 0);
            Click(action);
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<WorkspaceProblemsWindow>().Any());
            var dialog = Assert.Single(window.OwnedWindows.OfType<WorkspaceProblemsWindow>());
            var model = Assert.IsType<WorkspaceProblemsViewModel>(dialog.DataContext);
            await UiTestHost.WaitForAsync(() => model.ScanStatus.StartsWith("Checked", StringComparison.Ordinal) &&
                model.VisibleProblems.Count == (folderScope ? 2 : 1));
            Assert.False(dialog.FindControl<Button>("ProblemsAnalyze")!.IsVisible);
            Assert.Equal(Path.GetRelativePath(root.FullName, item.FullPath), model.ScopeLabel);
            Assert.Same(origin, owner.SelectedDocument);
            Assert.DoesNotContain(owner.Documents, tab => tab.SourcePath == file);
            Assert.DoesNotContain(model.VisibleProblems, problem => problem.FilePath == sibling);
            var probe = Assert.Single(model.VisibleProblems, problem => problem.FilePath == file);
            Assert.Equal("3:14", probe.Location);
            Assert.False(File.Exists(marker));
            if (folderScope)
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "explorer-scoped-problems.png", shell.ContentRoot)));
            if (changed)
                await File.WriteAllTextAsync(file, "'replaced after the scan'", token);
            model.Selected = probe;
            Click(dialog.FindControl<Button>("ProblemsGoToButton")!);
            if (changed)
            {
                await UiTestHost.WaitForAsync(() => model.ScanStatus.Contains("changed or is unavailable", StringComparison.Ordinal));
                Assert.Same(origin, owner.SelectedDocument);
                Assert.DoesNotContain(owner.Documents, tab => tab.SourcePath == file);
                Assert.True(dialog.IsVisible);
                dialog.Close();
            }
            else
            {
                await UiTestHost.WaitForAsync(() => !dialog.IsVisible && owner.SelectedDocument?.SourcePath == file);
                Assert.Equal(3, owner.SelectedDocument!.CaretLine);
                Assert.Equal(text, owner.SelectedDocument.Text);
            }
            Assert.False(File.Exists(marker));
        }
        finally { root.Delete(recursive: true); }
    }

    private static TreeViewItem? Row(Window window, FileExplorerItemViewModel item) =>
        window.GetVisualDescendants().OfType<TreeViewItem>().SingleOrDefault(row => ReferenceEquals(row.DataContext, item));

    private static Border? Badge(TreeViewItem? row) => row?.GetVisualDescendants().OfType<Border>()
        .FirstOrDefault(border => border.Name == "ExplorerParseIssueBadge" && ReferenceEquals(border.DataContext, row.DataContext));

    private static double Right(Control control, Visual relativeTo) => control.TranslatePoint(default, relativeTo)!.Value.X + control.Bounds.Width;

    private static void Click(Control control)
    {
        var top = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        top.MouseDown(point, MouseButton.Left);
        top.MouseUp(point, MouseButton.Left);
    }
}
