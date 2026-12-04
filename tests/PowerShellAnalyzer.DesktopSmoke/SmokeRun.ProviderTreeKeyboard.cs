using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyProviderTreeKeyboardAsync(MainWindow window, MainWindowViewModel owner,
        RunspaceTabViewModel runspace, Func<string, int, Task> submit, X11WorkbenchInput keys)
    {
        Stage("Browse and open a real file from a large provider drive with X11 keys");
        window.Height = window.MinHeight;
        const int count = 320;
        var folder = Directory.CreateDirectory(Path.Combine(scratch, "Field [raw]'s readings"));
        for (var i = 0; i < count; ++i)
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, $"Reading {i:D3} [raw].ps1"), $"# Reading {i}");

        const string name = "ZPsaReadings";
        await submit($"New-PSDrive -Name {name} -PSProvider FileSystem -Root '{folder.FullName.Replace("'", "''")}' -Scope Global | Out-Null", 0);
        await owner.RefreshProvidersCommand.ExecuteAsync(null);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
        var grid = FindByName<TreeDataGrid>(window, "ProviderTreeGrid");
        var source = runspace.ProviderTreeSource!;
        var drive = runspace.ProviderItems.Single(item => item.Name == name);
        var drivePath = new IndexPath(runspace.ProviderItems.IndexOf(drive));
        source.RowSelection!.SelectedIndex = drivePath;
        await WaitUntilAsync(() => grid.IsEffectivelyVisible && grid.RowsPresenter is not null &&
            ReferenceEquals(grid.Source, source) && drive.HasLoadedChildren);
        var driveIndex = source.Rows.ModelIndexToRowIndex(drivePath);
        var driveRow = (TreeDataGridRow)grid.RowsPresenter!.BringIntoView(driveIndex)!;
        Require(driveRow.TryGetCell(0)?.Focus() == true, "Could not focus the drive row.");
        await keys.SendAsync(Key.Enter, KeyModifiers.None);
        await WaitUntilAsync(() => drive.IsExpanded && drive.Children.Count == count && FullyVisible(driveIndex));

        var viewport = grid.RowsPresenter.FindAncestorOfType<ScrollContentPresenter>()!;
        var firstIndex = source.Rows.ModelIndexToRowIndex(drivePath.Append(0));
        var first = (TreeDataGridRow)grid.RowsPresenter.BringIntoView(firstIndex)!;
        source.RowSelection.SelectedIndex = drivePath.Append(0);
        Require(first.TryGetCell(0)?.Focus() == true, "Could not focus the first file.");
        var stride = Math.Max(1, (int)(viewport.Bounds.Height / first.Bounds.Height) - 1);
        var expected = drive.Children[stride];
        var location = runspace.CurrentLocationPath;
        var revision = runspace.LatestExecutionRequestId;
        await keys.SendAsync(Key.PageDown, KeyModifiers.None);
        await WaitUntilAsync(() => ReferenceEquals(runspace.SelectedProvider, expected) &&
            runspace.SelectedInspectorTarget?.DetailText == expected.DisplayPath && FullyVisible(firstIndex + stride));
        var clipboard = window.Clipboard!;
        await clipboard.SetTextAsync("no provider path copied yet");
        await keys.SendAsync(Key.C, KeyModifiers.Control);
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            while (!string.Equals(await clipboard.TryGetTextAsync().WaitAsync(timeout.Token), expected.LiteralProviderPath, StringComparison.Ordinal))
                await Task.Delay(30, timeout.Token);
        await keys.SendAsync(Key.Enter, KeyModifiers.None);
        await WaitUntilAsync(() => owner.SelectedDocument?.SourcePath == expected.DisplayPath);
        Require(owner.SelectedDocument!.Text == await File.ReadAllTextAsync(expected.DisplayPath), "Activated the wrong file content.");
        await CaptureAsync(window, "x11-provider-keyboard-open.png");

        Require(grid.TryGetRow(firstIndex + stride)?.TryGetCell(0)?.Focus() == true, "Could not return to the provider file row.");
        await keys.SendAsync(Key.End, KeyModifiers.Control);
        await WaitUntilAsync(() => source.Rows.ModelIndexToRowIndex(source.RowSelection.SelectedIndex) == source.Rows.Count - 1 &&
            FullyVisible(source.Rows.Count - 1));
        var terminal = source.RowSelection.SelectedItem!;
        var realized = grid.RowsPresenter.GetRealizedElements().OfType<TreeDataGridRow>().Count();
        MeasureResultsScrollTracks(window, grid, "ProviderScrollTracks");
        await keys.SendAsync(Key.Home, KeyModifiers.Control);
        await WaitUntilAsync(() => source.Rows.ModelIndexToRowIndex(source.RowSelection.SelectedIndex) == 0 && FullyVisible(0));
        Require(drive.IsExpanded && realized < count / 4 &&
            runspace.CurrentLocationPath == location && runspace.LatestExecutionRequestId == revision,
            "Paging expanded the wrong branch, materialized the tree, or changed the runspace.");
        _report["ProviderTreeKeyboard"] = new { Rows = count, Realized = realized, PageStride = stride,
            OpenedFile = expected.Name, End = terminal.Name, LocationUnchanged = true };

        bool FullyVisible(int index) => grid.TryGetRow(index) is { Bounds.Height: > 0 } row &&
            row.FindAncestorOfType<ScrollContentPresenter>() is { } rowsViewport &&
            row.TranslatePoint(default, rowsViewport) is { Y: >= -0.5 } position &&
            position.Y + row.Bounds.Height <= rowsViewport.Bounds.Height + 0.5;
    }
}
