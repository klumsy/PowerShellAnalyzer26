using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ProviderTreeKeyboardUiTests
{
    [AvaloniaFact]
    public async Task PagesALargeProviderTreeAndOpensTheExactFileWithoutChangingLocation()
    {
        var folder = Directory.CreateTempSubdirectory("psa-provider-keyboard-");
        try
        {
            var token = TestContext.Current.CancellationToken;
            for (var index = 0; index < 320; index++)
                await File.WriteAllTextAsync(Path.Combine(folder.FullName, $"Reading {index:D3} [raw].ps1"), $"# Reading {index}", token);

            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var (window, owner) = (shell.Window, shell.ViewModel);
            window.Width = 1120;
            window.Height = window.MinHeight;
            var runspace = owner.SelectedRunspace!;
            const string drive = "ZPsaReadings";
            runspace.CommandText = $"New-PSDrive -Name {drive} -PSProvider FileSystem -Root '{folder.FullName.Replace("'", "''", StringComparison.Ordinal)}' -Scope Global | Out-Null";
            await owner.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
            await owner.RefreshProvidersCommand.ExecuteAsync(null);
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;

            var grid = UiTestHost.FindRequiredDescendant<TreeDataGrid>(window, "ProviderTreeGrid");
            var source = runspace.ProviderTreeSource!;
            var mount = Assert.Single(runspace.ProviderItems, item => item.Name == drive);
            var mountPath = new IndexPath(runspace.ProviderItems.IndexOf(mount));
            var start = source.Rows.ModelIndexToRowIndex(mountPath);
            source.Expand(mountPath);
            await UiTestHost.WaitForAsync(() => mount is { HasLoadedChildren: true } && mount.Children.Count == 320 &&
                grid.IsEffectivelyVisible && grid.RowsPresenter is not null);
            var revision = runspace.LatestExecutionRequestId;
            var location = runspace.CurrentLocationPath;
            runspace.CommandText = "'unsubmitted command'";

            var scroll = UiTestHost.FindRequiredDescendant<ScrollViewer>(grid, "PART_ScrollViewer");
            var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(scroll, "PART_ContentPresenter");
            var track = UiTestHost.FindRequiredDescendant<ScrollBar>(scroll, "PART_HorizontalScrollBar");
            var firstPath = mountPath.Append(0);
            var firstIndex = source.Rows.ModelIndexToRowIndex(firstPath);
            source.RowSelection!.SelectedIndex = firstPath;
            var first = Assert.IsType<TreeDataGridRow>(grid.RowsPresenter!.BringIntoView(firstIndex));
            var nameCell = first.TryGetCell(0)!;
            Assert.True(nameCell.Focus());
            await UiTestHost.WaitForAsync(() => track.IsEffectivelyVisible && viewport.Bounds.Height > first.Bounds.Height);

            var delta = Math.Max(1, (int)(viewport.Bounds.Height / first.Bounds.Height) - 1);
            Assert.InRange(delta, 1, 20);
            var expectedIndex = firstIndex + delta;
            Press(Key.PageDown, PhysicalKey.PageDown);
            await UiTestHost.WaitForAsync(() => source.Rows.ModelIndexToRowIndex(source.RowSelection.SelectedIndex) == expectedIndex);
            var target = mount.Children[delta];
            await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedProvider, target) &&
                runspace.SelectedInspectorTarget?.DetailText == target.DisplayPath && IsVisible(expectedIndex));
            Assert.True(grid.TryGetRow(expectedIndex)!.TryGetCell(0)!.IsFocused);
            Assert.Equal(0, scroll.Offset.X);
            var trackTop = track.TranslatePoint(default, scroll)!.Value.Y;
            var viewportBottom = viewport.TranslatePoint(new Point(0, viewport.Bounds.Height), scroll)!.Value.Y;
            Assert.True(viewportBottom <= trackTop + 0.5);

            Press(Key.End, PhysicalKey.End, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => source.Rows.ModelIndexToRowIndex(source.RowSelection.SelectedIndex) == source.Rows.Count - 1 &&
                IsVisible(source.Rows.Count - 1));
            Press(Key.Home, PhysicalKey.Home, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => source.Rows.ModelIndexToRowIndex(source.RowSelection.SelectedIndex) == 0 && IsVisible(0));
            Assert.True(mount.IsExpanded);

            source.RowSelection.SelectedIndex = mountPath;
            var driveRow = Assert.IsType<TreeDataGridRow>(grid.RowsPresenter.BringIntoView(start));
            Assert.True(driveRow.TryGetCell(0)!.Focus());
            Press(Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => !mount.IsExpanded);
            Press(Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => mount.IsExpanded);
            await PageToFileAndOpenAsync();

            var next = mount.Children[delta + 1];
            var nextIndex = source.Rows.ModelIndexToRowIndex(mountPath.Append(delta + 1));
            grid.RowsPresenter.BringIntoView(nextIndex);
            await UiTestHost.WaitForAsync(() => IsVisible(nextIndex) && grid.TryGetRow(nextIndex)?.TryGetCell(0) is { Bounds.Width: > 0 });
            var nextCell = grid.TryGetRow(nextIndex)!.TryGetCell(0)!;
            var point = nextCell.TranslatePoint(new Point(nextCell.Bounds.Width / 2, nextCell.Bounds.Height / 2), window)!.Value;
            window.MouseMove(point);
            for (var click = 0; click < 2; click++)
            {
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }
            await UiTestHost.WaitForAsync(() => owner.SelectedDocument?.SourcePath == next.DisplayPath);

            Assert.Equal(location, runspace.CurrentLocationPath);
            Assert.Equal(revision, runspace.LatestExecutionRequestId);
            Assert.Equal("'unsubmitted command'", runspace.CommandText);

            async Task PageToFileAndOpenAsync()
            {
                var index = source.Rows.ModelIndexToRowIndex(mountPath.Append(delta));
                var row = Assert.IsType<TreeDataGridRow>(grid.RowsPresenter.BringIntoView(index));
                Assert.True(row.TryGetCell(0)!.Focus());
                source.RowSelection.SelectedIndex = mountPath.Append(delta);
                await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedProvider, target));
                Press(Key.C, PhysicalKey.C, RawInputModifiers.Control);
                Assert.Equal(target.LiteralProviderPath, await window.Clipboard!.TryGetTextAsync());
                Press(Key.Enter, PhysicalKey.Enter);
                await UiTestHost.WaitForAsync(() => owner.SelectedDocument?.SourcePath == target.DisplayPath);
                Assert.Equal(await File.ReadAllTextAsync(target.DisplayPath, token), owner.SelectedDocument!.Text);
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "provider-keyboard-browse-and-open.png", shell.ContentRoot)));
            }

            bool IsVisible(int index) => grid.TryGetRow(index) is { Bounds.Height: > 0 } row &&
                row.TranslatePoint(default, viewport) is { Y: >= -0.5 } position &&
                position.Y + row.Bounds.Height <= viewport.Bounds.Height + 0.5;

            void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                window.KeyPress(key, modifiers, physical, null);
                window.KeyRelease(key, modifiers, physical, null);
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
