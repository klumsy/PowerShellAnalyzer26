using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsFindUiTests
{
    [AvaloniaFact]
    public async Task FindNavigatesExactGroupedOccurrencesWithoutFilteringOrChangingOtherGroups()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var runspace = Assert.Single(owner.Runspaces);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        var summary = workspace.FindControl<TextBlock>("ResultsExplorerSummary")!;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var documentFind = editor.FindControl<TextBox>("FindTextBox")!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = """
            [pscustomobject]@{ Zone = 'North'; Name = 'Shared beacon'; Signal = 11 }
            1..36 | ForEach-Object { [pscustomobject]@{ Zone = ('Relay {0:00}' -f $_); Name = 'Idle'; Signal = $_ } }
            [pscustomobject]@{ Zone = 'South'; Name = 'Shared beacon'; Signal = 22 }
            """;
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 38);
        runspace.SelectedResultGrouping = "Zone";
        var source = runspace.GroupedResultsTreeSource!;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(grid.Source, source) && grid.IsEffectivelyVisible);
        var leaves = source.Items.Select((node, i) => (node, path: new IndexPath(i, 0)))
            .Where(x => x.node.Children[0].Row!["Name"] == "Shared beacon").ToArray();
        Assert.Equal(2, leaves.Length);
        var untouchedGroup = source.Items.Select((node, i) => (node, path: new IndexPath(i)))
            .First(x => x.node.Children[0].Row!["Name"] == "Idle").path;
        source.RowSelection!.SelectedIndex = untouchedGroup;
        var inspectedBefore = runspace.CurrentInspectorRawValue;
        Assert.True(grid.Focus());

        Press(Key.F, PhysicalKey.F, RawInputModifiers.Control);
        Assert.False(documentFind.IsEffectivelyVisible);
        var input = workspace.FindControl<TextBox>("ResultsFindInput")!;
        var count = workspace.FindControl<TextBlock>("ResultsFindCount")!;
        Assert.True(input.IsFocused);
        Assert.False(summary.IsEffectivelyVisible);
        window.KeyTextInput("Shared beacon");
        await UiTestHost.WaitForAsync(() => count.Text == "2 matches");
        Assert.Equal(untouchedGroup, source.RowSelection.SelectedIndex);
        Assert.Same(inspectedBefore, runspace.CurrentInspectorRawValue);
        Assert.All(leaves, leaf => Assert.Equal(-1, source.Rows.ModelIndexToRowIndex(leaf.path)));

        await ChooseAsync(0, RawInputModifiers.None);
        Assert.Equal(-1, source.Rows.ModelIndexToRowIndex(leaves[1].path));
        await ChooseAsync(1, RawInputModifiers.None);
        await ChooseAsync(0, RawInputModifiers.Shift);
        Assert.Equal(-1, source.Rows.ModelIndexToRowIndex(untouchedGroup.Append(0)));
        Assert.Equal("Zone", runspace.SelectedResultGrouping);
        Assert.Same(source, runspace.GroupedResultsTreeSource);
        Assert.Equal(38, runspace.VisibleResultRows.Count);
        var bar = workspace.FindControl<Control>("ResultsFindControls")!;
        Assert.InRange(bar.Bounds.Width, 220, 280);
        Assert.True(input.Bounds.Width >= 80);
        await UiTestHost.CaptureAsync(window, "results-find-grouped-minimum.png", shell.ContentRoot);
        Press(Key.Escape, PhysicalKey.Escape);
        Assert.True(grid.IsKeyboardFocusWithin);
        Assert.True(summary.IsEffectivelyVisible);
        Assert.Equal(leaves[0].path, source.RowSelection.SelectedIndex);
        Press(Key.C, PhysicalKey.C, RawInputModifiers.Control);
        Assert.Equal(CapturedRowClipboardText.Format(leaves[0].node.Children[0], source), await window.Clipboard!.TryGetTextAsync());
        Assert.True(editor.FocusEditor());
        Press(Key.F, PhysicalKey.F, RawInputModifiers.Control);
        Assert.True(documentFind.IsFocused);

        async Task ChooseAsync(int match, RawInputModifiers modifier)
        {
            Press(Key.Enter, PhysicalKey.Enter, modifier);
            var path = leaves[match].path;
            var model = leaves[match].node.Children[0];
            await UiTestHost.WaitForAsync(() => ReferenceEquals(source.RowSelection.SelectedItem, model) &&
                ReferenceEquals(runspace.CurrentInspectorRawValue, model.Row!.Source));
            Assert.Equal(path, source.RowSelection.SelectedIndex);
            Assert.True(input.IsFocused);
            Assert.Equal($"{match + 1} / 2", count.Text);
            var column = Array.FindIndex(grid.Columns!.ToArray(), col => Equals(col.Tag, "Name"));
            Assert.True(column >= 0);
            var dump = "No layout sample";
            try
            {
                await UiTestHost.WaitForAsync(() =>
                {
                    var rowIndex = source.Rows.ModelIndexToRowIndex(path);
                    var realized = grid.TryGetRow(rowIndex);
                    var cell = realized?.TryGetCell(column);
                    var viewport = cell?.FindAncestorOfType<ScrollContentPresenter>();
                    var p = viewport is not null ? cell!.TranslatePoint(default, viewport) : null;
                    dump = $"row {rowIndex}, realized {realized?.Bounds}, cell {cell?.Bounds}, position {p}, viewport {viewport?.Bounds}, " +
                        $"offset {grid.Scroll?.Offset}, extent {grid.Scroll?.Extent}, width {grid.Scroll?.Viewport}";
                    return p is { X: >= -1, Y: >= -1 } && p.Value.X + cell!.Bounds.Width <= viewport!.Bounds.Width + 1 &&
                        p.Value.Y + cell.Bounds.Height <= viewport.Bounds.Height + 1;
                }, timeoutMs: 2000);
            }
            catch (TimeoutException)
            {
                await UiTestHost.CaptureAsync(window, "results-find-scroll-failure.png", shell.ContentRoot);
                Assert.Fail(dump);
            }
        }

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }

    [AvaloniaFact]
    public async Task HierarchyFindSearchesOnlyPublishedNodesAndRetiresOnModeChange()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        var runspace = Assert.Single(owner.Runspaces);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = workspace.FindControl<TreeDataGrid>("HierarchicalResultsTreeGrid")!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.IsHierarchicalResultsMode = true;
        runspace.CommandText = "[ordered]@{ Station = 'Beacon'; Flag = 'Ready' }";
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.HierarchicalResultRoots.Count == 1 && grid.IsEffectivelyVisible);
        var root = Assert.Single(runspace.HierarchicalResultRoots);
        var source = runspace.HierarchicalResultsTreeSource!;
        var placeholder = Assert.Single(root.Children);
        Assert.True(placeholder.IsPlaceholder);
        source.RowSelection!.SelectedIndex = new IndexPath(0);
        Assert.True(grid.Focus());
        Press(Key.F, PhysicalKey.F, RawInputModifiers.Meta);
        var input = workspace.FindControl<TextBox>("ResultsFindInput")!;
        var count = workspace.FindControl<TextBlock>("ResultsFindCount")!;
        Assert.True(input.IsFocused);
        window.KeyTextInput("Beacon");
        await UiTestHost.WaitForAsync(() => count.Text == "No matches");
        Assert.Same(placeholder, Assert.Single(root.Children));

        source.Expand(new IndexPath(0));
        await UiTestHost.WaitForAsync(() => root.Children.Count == 2 && count.Text == "1 match");
        source.Collapse(new IndexPath(0));
        Press(Key.Enter, PhysicalKey.Enter);
        Assert.Equal("Station", runspace.SelectedHierarchicalResultNode?.Name);
        Assert.Equal("Beacon", runspace.SelectedHierarchicalResultNode?.Contents);
        Assert.True(input.IsFocused);
        await UiTestHost.CaptureAsync(window, "results-find-hierarchy.png", shell.ContentRoot);
        runspace.IsHierarchicalResultsMode = false;
        await UiTestHost.WaitForAsync(() => !input.IsEffectivelyVisible);
        Assert.Null(runspace.SelectedResultRow);

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }

    [AvaloniaFact]
    public async Task FindRejectsAReentrantFocusChangeAndRequeriesTheCurrentDisplayedColumns()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        var runspace = Assert.Single(owner.Runspaces);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        var input = workspace.FindControl<TextBox>("ResultsFindInput")!;
        var count = workspace.FindControl<TextBlock>("ResultsFindCount")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.SelectedResultGrouping = RunspaceTabViewModel.NoResultGrouping;
        runspace.CommandText = "[pscustomobject]@{ Name = 'Alpha'; Secret = 'needle-value' }; [pscustomobject]@{ Name = 'Beta'; Secret = 'other' }";
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 2 && grid.IsEffectivelyVisible);
        var source = runspace.GroupedResultsTreeSource!;
        source.RowSelection!.SelectedIndex = new IndexPath(1);
        var selection = source.RowSelection.SelectedItem;
        Assert.True(grid.Focus());
        Press(Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        var selectedRow = grid.TryGetRow(source.Rows.ModelIndexToRowIndex(new IndexPath(1)))!;
        var menu = Assert.IsType<ContextMenu>(selectedRow.ContextMenu);
        Assert.True(menu.IsOpen);
        var findMenu = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Find in Results"));
        findMenu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.True(input.IsFocused);
        window.KeyTextInput("needle-value");
        await UiTestHost.WaitForAsync(() => count.Text == "1 match");
        grid.SelectionChanging += StealFocus;
        Press(Key.Enter, PhysicalKey.Enter);
        grid.SelectionChanging -= StealFocus;
        Assert.True(command.IsFocused);
        Assert.Same(selection, source.RowSelection.SelectedItem);
        Assert.Equal("1 match", count.Text);

        owner.SetGroupedResultColumnVisible(runspace, "Secret", visible: false);
        await UiTestHost.WaitForAsync(() => !ReferenceEquals(grid.Source, source) && count.Text == "No matches");
        var current = runspace.GroupedResultsTreeSource!;
        Assert.Same(selection!.Row, current.RowSelection!.SelectedItem?.Row);
        Assert.True(input.Focus());
        input.SelectAll();
        window.KeyTextInput("Alpha");
        await UiTestHost.WaitForAsync(() => count.Text == "1 match");
        input.SelectAll();
        window.KeyTextInput("missing");
        Press(Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => count.Text == "No matches");
        Assert.Same(selection.Row, current.RowSelection.SelectedItem?.Row);
        Assert.True(input.IsFocused);
        await owner.NewRunspaceCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !ReferenceEquals(runspace, owner.SelectedRunspace) && !input.IsEffectivelyVisible);
        Assert.Same(selection.Row, current.RowSelection.SelectedItem?.Row);

        void StealFocus(object? sender, System.ComponentModel.CancelEventArgs e) => Assert.True(command.Focus());
        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }
}
