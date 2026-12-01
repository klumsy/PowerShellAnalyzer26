using System.Management.Automation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorHierarchyEditUiTests
{
    [AvaloniaTheory]
    [InlineData(true, 0)]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public async Task ConfirmedNoteEditRefreshesTheExactObjectCaptionAndCell(bool editExpandedBranch, int heldPage)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var clipboard = Assert.IsAssignableFrom<IClipboard>(window.Clipboard);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.IsHierarchicalResultsMode = true;
        var holdFirstPage = heldPage == 1;
        var holdContinuation = heldPage == 2;
        var holdCapturedPage = heldPage > 0;
        runspace.CommandText = holdContinuation ? """
            [pscustomobject]@{ Count = 5 }
            $wide = [ordered]@{}
            foreach ($index in 1..24) { $wide["Field$index"] = $null }
            $wide['Count'] = 5
            [pscustomobject]$wide
            """ : """
            [pscustomobject]@{ Count = 5 }
            [pscustomobject]@{ Count = 5 }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        var grid = workspace.FindControl<TreeDataGrid>("HierarchicalResultsTreeGrid")!;
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 2 &&
            runspace.HierarchicalResultRoots.Count == 2 && grid.IsEffectivelyVisible);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var sheet = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;

        var source = runspace.HierarchicalResultsTreeSource!;
        var otherPath = new IndexPath(0);
        var editedPath = new IndexPath(1);
        var otherChildPath = new IndexPath(0, 0);
        var editedChildPath = new IndexPath(1, holdContinuation ? 24 : 0);
        var otherRoot = Model(otherPath);
        var editedRoot = Model(editedPath);
        var otherObject = Assert.IsType<PSObject>(otherRoot.RawValue);
        var editedObject = Assert.IsType<PSObject>(editedRoot.RawValue);
        Assert.NotSame(otherObject, editedObject);
        Assert.Same(runspace.ResultRows[0], otherObject);
        Assert.Same(runspace.ResultRows[1], editedObject);

        var token = TestContext.Current.CancellationToken;
        var releasePage = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var capturedPage = new TaskCompletionSource<IReadOnlyList<HierarchicalResultNodeViewModel>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (holdFirstPage)
        {
            var read = Assert.IsType<Func<CancellationToken, IReadOnlyList<HierarchicalResultNodeViewModel>>>(editedRoot.TakeLoader());
            editedRoot = new(editedRoot.Name, editedRoot.TypeName, editedRoot.Contents, editedObject, Hold(read));
            // Wrap the real projection at its read boundary to hold a captured (not just queued) page.
            runspace.HierarchicalResultRoots[1] = editedRoot;
        }

        await ExpandAsync(otherRoot);
        if (holdFirstPage)
        {
            Click(window, UiTestHost.FindRequiredDescendant<ShapePath>(await RowAsync(editedRoot), "ChevronPath"));
        }
        else if (holdContinuation)
        {
            await ExpandAsync(editedRoot, expectContinuation: true);
            var read = Assert.IsType<Func<CancellationToken, IReadOnlyList<HierarchicalResultNodeViewModel>>>(
                editedRoot.Children[^1].TakeNextPage());
            var gate = HierarchicalResultNodeViewModel.Continuation(ResultHierarchyRowShape.Properties, Hold(read));
            editedRoot.Children[^1] = gate;
            var continuationRow = await BringRowAsync(editedChildPath, gate);
            Click(window, UiTestHost.FindRequiredDescendant<Button>(continuationRow, "HierarchyLoadMoreButton"));
        }
        if (holdCapturedPage)
        {
            var page = await capturedPage.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.Equal(5, Assert.IsType<int>(Assert.Single(page).RawValue));
            AssertPagePending();
        }
        else if (editExpandedBranch)
        {
            await ExpandAsync(editedRoot);
        }
        var otherChild = Model(otherChildPath);
        var loadedChild = editExpandedBranch && !holdCapturedPage ? Model(editedChildPath) : null;
        Assert.Equal("Count", otherChild.Name);
        var initialOtherRow = holdContinuation ? await BringRowAsync(otherChildPath, otherChild) : await RowAsync(otherChild);
        Assert.Equal("5", Contents(initialOtherRow).Text);
        if (loadedChild is not null)
        {
            Assert.Equal("Count", loadedChild.Name);
            Assert.Equal("5", Contents(await RowAsync(loadedChild)).Text);
        }

        var editedRootRow = holdContinuation ? await BringRowAsync(editedPath, editedRoot) : await RowAsync(editedRoot);
        Click(window, UiTestHost.FindRequiredDescendant<TextBlock>(editedRootRow, "HierarchyNameText"));
        if (holdContinuation)
        {
            runspace.InspectorSearchText = "Count";
        }
        await UiTestHost.WaitForAsync(() => editedRootRow.IsSelected &&
            ReferenceEquals(runspace.CurrentInspectorRawValue, editedObject) && runspace.InspectionRequest is null &&
            PropertyRow()?.DataContext is PropertyEntryViewModel { IsEditable: true, DisplayValue: "5" });
        var picker = inspector.FindControl<ComboBox>("InspectorTargetPicker")!;
        var targetBefore = Assert.IsType<InspectorTargetViewModel>(picker.SelectedItem);
        Assert.Equal("(2) Output: Count=5", targetBefore.DisplayName);
        var beforeSnapshot = runspace.CurrentInspectorSnapshot;
        var beforeEntry = Assert.IsType<PropertyEntryViewModel>(PropertyRow()!.DataContext);

        Click(window, PropertyRow()!);
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => Editor()?.IsFocused == true);
        window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
        window.KeyTextInput("9");
        Assert.Equal("9", Editor()!.Text);
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => runspace.InspectionRequest is null && !beforeEntry.IsCommitting &&
            runspace.CurrentInspectorSnapshot is { } snapshot && !ReferenceEquals(beforeSnapshot, snapshot) &&
            PropertyRow()?.DataContext is PropertyEntryViewModel { DisplayValue: "9" } && Editor() is null);

        if (!holdContinuation)
        {
            await UiTestHost.WaitForAsync(() => runspace.VisibleResultRows.Any(row => row.OutputIndex == 1 && row["Count"] == "9"));
        }

        Assert.Equal(5, Assert.IsType<int>(otherObject.Properties["Count"].Value));
        Assert.Equal(9, Assert.IsType<int>(editedObject.Properties["Count"].Value));
        Assert.Same(source, grid.Source);
        Assert.Same(otherRoot, Model(otherPath));
        Assert.Same(editedRoot, Model(editedPath));
        Assert.Same(otherChild, Model(otherChildPath));
        if (loadedChild is not null)
        {
            Assert.Same(loadedChild, Model(editedChildPath));
        }
        AssertExpansion(otherPath, true);
        AssertExpansion(editedPath, editExpandedBranch);
        AssertSelectedRoot();
        if (editExpandedBranch && !holdCapturedPage && Environment.GetEnvironmentVariable("PSA_INSPECTOR_HIERARCHY_EDIT_ARTIFACT_ROOT") is { Length: > 0 } artifactRoot)
        {
            await UiTestHost.CaptureAsync(window, "inspector-hierarchy-confirmed-edit.png", artifactRoot);
        }

        Assert.Same(targetBefore, picker.SelectedItem);
        Assert.Equal("(2) Output: Count=9", targetBefore.DisplayName);
        var otherRootRow = holdContinuation ? await BringRowAsync(otherPath, otherRoot) : await RowAsync(otherRoot);
        Assert.Equal("Count=5", Contents(otherRootRow).Text);
        Assert.Equal("Count=9", UiTestHost.FindRequiredDescendant<TextBlock>(picker, "InspectorTargetIdentity").Text);
        Assert.Equal("#2", UiTestHost.FindRequiredDescendant<TextBlock>(picker, "InspectorTargetOrdinal").Text);
        if (!holdFirstPage)
        {
            editedRootRow = holdContinuation ? await BringRowAsync(editedPath, editedRoot) : editedRootRow;
            Assert.Equal("Count=9", Contents(editedRootRow).Text);
            Assert.Equal("Count=9", await CopyContentsAsync(editedRootRow));
        }

        if (holdCapturedPage)
        {
            AssertPagePending();
            releasePage.SetResult();
            await UiTestHost.WaitForAsync(() => editedRoot.Children[^1] is { Name: "Count", IsPlaceholder: false });
            Assert.Same(Assert.Single(await capturedPage.Task), editedRoot.Children[^1]);
            AssertSelectedRoot();
        }
        else if (!editExpandedBranch)
        {
            await ExpandAsync(editedRoot);
        }
        var editedChild = Model(editedChildPath);
        var otherRow = holdContinuation ? await BringRowAsync(otherChildPath, otherChild) : await RowAsync(otherChild);
        var otherCopy = await CopyContentsAsync(otherRow);
        Assert.Equal(("5", "5"), (Contents(otherRow).Text, otherCopy));
        var editedRow = holdContinuation ? await BringRowAsync(editedChildPath, editedChild) : await RowAsync(editedChild);
        var editedCopy = await CopyContentsAsync(editedRow);
        // Check both the rendered value and the actual clipboard so baseline reports both stale surfaces.
        Assert.Equal(("9", "9"), (Contents(editedRow).Text, editedCopy));
        Assert.Equal(9, Assert.IsType<int>(editedChild.RawValue));
        if (holdContinuation && Environment.GetEnvironmentVariable("PSA_INSPECTOR_HIERARCHY_EDIT_ARTIFACT_ROOT") is { Length: > 0 } continuationArtifactRoot)
        {
            await UiTestHost.CaptureAsync(window, "late-results-continuation-after-edit.png", continuationArtifactRoot);
        }

        HierarchicalResultNodeViewModel Model(IndexPath path)
        {
            Assert.True(source.TryGetModelAt(path, out var node));
            return node;
        }

        void AssertExpansion(IndexPath path, bool expanded)
        {
            var index = source.Rows.ModelIndexToRowIndex(path);
            Assert.True(index >= 0);
            Assert.Equal(expanded, Assert.IsAssignableFrom<IExpander>(source.Rows[index]).IsExpanded);
        }

        void AssertSelectedRoot()
        {
            Assert.Equal(editedPath, source.RowSelection!.SelectedIndex);
            Assert.Same(editedRoot, source.RowSelection.SelectedItem);
            Assert.Same(editedRoot, runspace.SelectedHierarchicalResultNode);
            Assert.Same(editedObject, runspace.CurrentInspectorRawValue);
        }

        Func<CancellationToken, IReadOnlyList<HierarchicalResultNodeViewModel>> Hold(
            Func<CancellationToken, IReadOnlyList<HierarchicalResultNodeViewModel>> read) => lifetime =>
        {
            var page = read(lifetime);
            capturedPage.SetResult(page);
            releasePage.Task.WaitAsync(TimeSpan.FromSeconds(15), lifetime).GetAwaiter().GetResult();
            return page;
        };

        void AssertPagePending()
        {
            if (holdContinuation)
            {
                Assert.True(editedRoot.Children[^1].IsLoadingPage);
            }
            else
            {
                Assert.True(Assert.Single(editedRoot.Children).IsPlaceholder);
            }
        }

        async Task ExpandAsync(HierarchicalResultNodeViewModel root, bool expectContinuation = false)
        {
            var row = await RowAsync(root);
            Click(window, UiTestHost.FindRequiredDescendant<ShapePath>(row, "ChevronPath"));
            await UiTestHost.WaitForAsync(() => expectContinuation
                ? root.Children.Count == 25 && root.Children[^1].IsContinuation
                : root.Children.Count == 1 && root.Children[0] is { Name: "Count", IsPlaceholder: false });
        }

        Task<TreeDataGridRow> BringRowAsync(IndexPath path, HierarchicalResultNodeViewModel model)
        {
            grid.RowsPresenter!.BringIntoView(source.Rows.ModelIndexToRowIndex(path));
            return RowAsync(model);
        }

        async Task<TreeDataGridRow> RowAsync(HierarchicalResultNodeViewModel model)
        {
            TreeDataGridRow? row = null;
            await UiTestHost.WaitForAsync(() => (row = grid.GetVisualDescendants().OfType<TreeDataGridRow>()
                .SingleOrDefault(candidate => candidate.IsEffectivelyVisible && candidate.Bounds.Height > 0 &&
                    ReferenceEquals(candidate.Model, model))) is not null);
            return row!;
        }

        ListBoxItem? PropertyRow() => sheet.GetVisualDescendants().OfType<ListBoxItem>()
            .SingleOrDefault(item => item.IsEffectivelyVisible && item.DataContext is PropertyEntryViewModel { Name: "Count" });

        TextBox? Editor() => sheet.GetVisualDescendants().OfType<TextBox>()
            .SingleOrDefault(text => text.Classes.Contains("inspector-text-editor") && text.IsEffectivelyVisible);

        static TextBlock Contents(TreeDataGridRow row) =>
            UiTestHost.FindRequiredDescendant<TextBlock>(row, "HierarchyContentsText");

        async Task<string?> CopyContentsAsync(TreeDataGridRow row)
        {
            await clipboard.SetTextAsync("before hierarchy copy");
            Click(window, Contents(row), MouseButton.Right);
            await UiTestHost.WaitForAsync(() => row.ContextMenu?.IsOpen == true);
            var menu = row.ContextMenu!;
            var action = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Copy Cell"));
            await UiTestHost.WaitForAsync(() => action.IsEffectivelyVisible && action.Bounds.Height > 0);
            Click(Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(action)), action);
            await UiTestHost.WaitForAsync(() => !menu.IsOpen);
            return await clipboard.TryGetTextAsync();
        }

        static void Click(TopLevel topLevel, Control control, MouseButton button = MouseButton.Left)
        {
            var point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, topLevel)!.Value;
            topLevel.MouseDown(point, button);
            topLevel.MouseUp(point, button);
        }
    }
}
