using System.Collections.Specialized;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorPathUiTests
{
    [AvaloniaFact]
    public async Task SearchRevealsTheNestedMatchAndRestoresUnfilteredDisclosure()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1040;
        window.Height = 760;
        window.SetInspectorPaneWidth(220);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var details = inspector.FindControl<ToggleButton>("InspectorDetailsToggle")!;
        var tree = inspector.FindControl<TreeView>("InspectorDetailsTree")!;
        var filter = inspector.FindControl<TextBox>("InspectorPropertyFilter")!;
        var sheet = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var noMatches = inspector.FindControl<TextBlock>("InspectorTreeNoMatches")!;
        var path = inspector.FindControl<TextBlock>("InspectorSelectedPath")!;

        runspace.CommandText = """
            [ordered]@{
                Network = [pscustomobject]@{ Gateway = [pscustomobject]@{ Address = 'edge-north' } }
                Storage = [pscustomobject]@{ Tier = 'Archive' }
            }
            [ordered]@{
                Network = [pscustomobject]@{ Gateway = [pscustomobject]@{ Address = 'edge-south' } }
                Storage = [pscustomobject]@{ Tier = 'Active' }
            }
            """;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.InspectorTargets.Count == 2 &&
            runspace.PropertyTree.Count == 1 && details.Bounds.Width > 0);
        var snapshot = runspace.CurrentInspectorSnapshot;
        Click(window, details);
        await ExpandAsync("$");
        await ExpandAsync("$['Storage']");
        Assert.False(Row("$['Network']")!.IsExpanded);
        Click(window, details);
        await UiTestHost.WaitForAsync(() => !tree.IsEffectivelyVisible);

        Assert.True(filter.Focus());
        window.KeyTextInput("edge-north");
        const string address = "$['Network'].Gateway.Address";
        await UiTestHost.WaitForAsync(() => runspace.FindInlineSheetRow(address) is not null);
        Assert.Null(runspace.SelectedPropertyPath);
        await RevealMatchInDetailsAsync();
        await UiTestHost.WaitForAsync(() => Row(address) is { Bounds.Height: > 0, IsFocused: true } &&
            Row("$['Storage']") is null && path.Text == address);
        Assert.True(Row("$")!.IsExpanded && Row("$['Network']")!.IsExpanded && Row("$['Network'].Gateway")!.IsExpanded);
        Assert.Equal("edge-north", runspace.SelectedPropertyValue);
        var preview = Assert.Single(Row(address)!.GetVisualDescendants().OfType<TextBlock>(), label => label.Text == "edge-north");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-search-matching-path-220.png", shell.ContentRoot)));
        Assert.False(Assert.Single(preview.TextLayout.TextLines).HasCollapsed, $"Depth-three value has only {preview.Bounds.Width:0.0} DIP.");

        // Collapsing a search result does not overwrite the unfiltered expansion choices.
        var root = Row("$")!;
        Assert.True(root.Focus());
        window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
        await UiTestHost.WaitForAsync(() => !root.IsExpanded);
        await RevealMatchInDetailsAsync();
        await UiTestHost.WaitForAsync(() => root.IsExpanded && Row(address) is { IsFocused: true });
        Assert.True(root.Focus());
        window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
        await UiTestHost.WaitForAsync(() => !root.IsExpanded);
        Assert.True(filter.Focus());
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => Row("$['Storage']") is { IsExpanded: true } && Row("$['Storage'].Tier") is not null);
        Assert.True(Row("$")!.IsExpanded);
        Assert.False(Row("$['Network']")!.IsExpanded);
        Assert.Null(Row(address));
        Assert.True(filter.IsFocused);
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);

        window.KeyTextInput("nothing matches here");
        await UiTestHost.WaitForAsync(() => noMatches.IsEffectivelyVisible && runspace.PropertyTree.Count == 0);
        Assert.Null(runspace.SelectedPropertyPath);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => Row("$['Storage']") is { IsExpanded: true });

        runspace.SelectedInspectorTarget = runspace.InspectorTargets[1];
        await UiTestHost.WaitForAsync(() => runspace.CurrentInspectorSnapshot is { } replacement &&
            !ReferenceEquals(snapshot, replacement) && Row("$") is { Bounds.Height: > 0, IsExpanded: false });
        Assert.Null(Row("$['Storage']"));

        async Task RevealMatchInDetailsAsync()
        {
            Assert.True(filter.Focus());
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            var entry = runspace.FindInlineSheetRow(address)!;
            await UiTestHost.WaitForAsync(() => sheet.ContainerFromItem(entry) is { IsFocused: true });
            window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            window.KeyRelease(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            var row = Assert.IsType<ListBoxItem>(sheet.ContainerFromItem(entry));
            await UiTestHost.WaitForAsync(() => row.ContextMenu?.IsOpen == true);
            var reveal = Assert.Single(row.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Reveal in Details Tree"));
            reveal.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }

        TreeViewItem? Row(string capturedPath) => tree.GetVisualDescendants().OfType<TreeViewItem>()
            .SingleOrDefault(row => row.IsEffectivelyVisible && row.DataContext is PropertyNodeViewModel node && node.CapturedPath == capturedPath);

        void SelectTreeRow(TreeViewItem row) => Click(window, row.GetVisualDescendants().OfType<TextBlock>()
            .First(text => text.FindAncestorOfType<TreeViewItem>() == row));

        async Task ExpandAsync(string capturedPath)
        {
            await UiTestHost.WaitForAsync(() => Row(capturedPath) is { Bounds.Height: > 0 });
            var row = Row(capturedPath)!;
            SelectTreeRow(row);
            window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            await UiTestHost.WaitForAsync(() => row.IsExpanded);
        }
    }

    [AvaloniaFact]
    public async Task NestedPathKeepsItsLeafAtNarrowWidthsAndCopiesInEitherDock()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var pane = window.FindControl<Border>("InspectorPane")!;
        var pathBar = inspector.FindControl<Grid>("InspectorPathBar")!;
        var path = inspector.FindControl<TextBlock>("InspectorSelectedPath")!;
        var copy = inspector.FindControl<Button>("InspectorCopyPathButton")!;
        var copyName = inspector.FindControl<Button>("InspectorCopyNameButton")!;
        var copyValue = inspector.FindControl<Button>("InspectorCopyValueButton")!;
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var details = inspector.FindControl<ToggleButton>("InspectorDetailsToggle")!;
        var tabs = inspector.FindControl<TabControl>("InspectorDetailsTabs")!;
        var tree = inspector.FindControl<TreeView>("InspectorDetailsTree")!;
        var filter = inspector.FindControl<TextBox>("InspectorPropertyFilter")!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var dockButton = workspace.FindControl<ToggleButton>("DockPropertiesButton")!;
        var outputHost = workspace.FindControl<Grid>("OutputPropertiesHost")!;
        var outputPane = workspace.FindControl<Border>("OutputPropertiesPane")!;
        var clipboard = window.Clipboard!;
        const string branch = "$.DeploymentConfiguration";
        const string collection = branch + "['Regional worker''s pool']";
        const string leaf = collection + "[1]";

        Assert.False(copy.IsEffectivelyEnabled);
        Assert.Equal("Copy Path", AutomationProperties.GetName(copy));
        Assert.Equal("Copy Name", AutomationProperties.GetName(copyName));
        Assert.Equal("Copy Value", AutomationProperties.GetName(copyValue));
        window.SetInspectorPaneWidth(220);
        runspace.CommandText = "[pscustomobject]@{ DeploymentConfiguration = [ordered]@{ " +
            "\"Regional worker's pool\" = @('Standby', 'Ready for rollout') } }";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.CurrentInspectorSnapshot is not null && pane.Bounds.Width == 220);
        Assert.Equal(branch, path.Text);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        var snapshot = runspace.CurrentInspectorSnapshot;

        Click(window, details);
        await SelectAsync("$", expand: true);
        await AssertPathAsync("$", collapsed: false);
        Click(window, copy);
        Assert.Equal("$", await clipboard.TryGetTextAsync());
        await SelectAsync(branch, expand: true);
        await SelectAsync(collection, expand: true);
        await SelectAsync(leaf);
        await AssertPathAsync(leaf, collapsed: true);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-single-row-footer-220.png", shell.ContentRoot)));
        Assert.Equal("Ready for rollout", runspace.SelectedPropertyValue);
        Assert.Null(runspace.ActiveInspectorEntry);
        var focus = window.FocusManager!.GetFocusedElement();
        Click(window, copy);
        Assert.Equal(leaf, await clipboard.TryGetTextAsync());
        Click(window, copyName);
        Assert.Equal(runspace.SelectedPropertyNode!.Name, await clipboard.TryGetTextAsync());
        Click(window, copyValue);
        Assert.Equal("Ready for rollout", await clipboard.TryGetTextAsync());
        await clipboard.SetTextAsync("sentinel");
        Press(Key.C, PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal("Ready for rollout", await clipboard.TryGetTextAsync());
        Press(Key.N, PhysicalKey.N, RawInputModifiers.Meta | RawInputModifiers.Shift);
        Assert.Equal(runspace.SelectedPropertyNode!.Name, await clipboard.TryGetTextAsync());
        Assert.Same(focus, window.FocusManager.GetFocusedElement());

        // Reentering the already selected summary row selects its root property again.
        Click(window, Assert.IsType<ListBoxItem>(list.ContainerFromItem(list.SelectedItem!)));
        await UiTestHost.WaitForAsync(() => path.Text == branch);
        await SelectAsync(leaf);

        window.SetInspectorPaneWidth(520);
        await UiTestHost.WaitForAsync(() => pane.Bounds.Width == 520);
        await AssertPathAsync(leaf, collapsed: false);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-captured-path-wide.png", shell.ContentRoot)));

        Click(window, dockButton);
        await UiTestHost.WaitForAsync(() => outputHost.Children.Contains(inspector) && outputPane.Bounds.Width == 240);
        Assert.Same(inspector, Assert.Single(window.GetVisualDescendants().OfType<InspectorToolView>()));
        await AssertPathAsync(leaf, collapsed: true);
        Assert.True(details.Focus());
        Press(Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.True(copy.IsFocused);
        await clipboard.SetTextAsync("sentinel");
        Press(Key.Space, PhysicalKey.Space);
        Assert.Equal(leaf, await clipboard.TryGetTextAsync());
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
        Click(window, Tab("Captured"));
        var captured = inspector.FindControl<TextBox>("InspectorCapturedValue")!;
        await UiTestHost.WaitForAsync(() => captured.IsEffectivelyVisible && captured.Text == "Ready for rollout");
        Assert.Equal(leaf, path.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-single-row-footer-docked.png", shell.ContentRoot)));

        Click(window, Tab("Tree"));
        filter.Text = "Ready for rollout";
        await UiTestHost.WaitForAsync(() => runspace.PropertyTree.SingleOrDefault()?.Children.SingleOrDefault()?
            .Children.SingleOrDefault()?.Children.Count == 1 && path.Text == leaf);
        await SelectAsync("$", expand: true);
        await SelectAsync(branch, expand: true);
        await SelectAsync(collection, expand: true);
        await SelectAsync(leaf);
        Assert.Equal(leaf, path.Text);
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);

        filter.Text = "no captured match";
        await UiTestHost.WaitForAsync(() => !copy.IsEffectivelyEnabled && path.Text == "No path");
        Assert.Null(ToolTip.GetTip(path));

        TabItem Tab(string header) => Assert.Single(tabs.Items.OfType<TabItem>(), tab => Equals(tab.Header, header));

        TreeViewItem? Row(string capturedPath) => tree.GetVisualDescendants().OfType<TreeViewItem>()
            .FirstOrDefault(row => row.IsEffectivelyVisible && row.DataContext is PropertyNodeViewModel node &&
                node.CapturedPath == capturedPath);

        async Task SelectAsync(string capturedPath, bool expand = false)
        {
            await UiTestHost.WaitForAsync(() => Row(capturedPath) is { Bounds.Height: > 0 });
            var row = Row(capturedPath)!;
            var header = row.GetVisualDescendants().OfType<TextBlock>().First(text =>
                text.FindAncestorOfType<TreeViewItem>() == row);
            header.BringIntoView();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
            Click(window, header);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(tree.SelectedItem, row.DataContext));
            if (expand && !row.IsExpanded)
            {
                Press(Key.Right, PhysicalKey.ArrowRight);
                await UiTestHost.WaitForAsync(() => row.IsExpanded);
            }
        }

        async Task AssertPathAsync(string expected, bool collapsed)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
            Assert.Equal(expected, path.Text);
            Assert.Equal(expected, ToolTip.GetTip(path));
            var line = Assert.Single(path.TextLayout.TextLines);
            Assert.Equal(collapsed, line.HasCollapsed);
            if (collapsed)
            {
                var rendered = string.Concat(line.TextRuns.OfType<ShapedTextRun>().Select(run => run.Text.ToString()));
                Assert.EndsWith("pool'][1]", rendered);
                Assert.DoesNotContain("DeploymentConfiguration", rendered);
            }

            var footer = inspector.FindControl<Border>("InspectorActionBar")!;
            Assert.InRange(footer.Bounds.Height, 24, 27);
            Assert.InRange(path.Bounds.Width, 82, double.PositiveInfinity);
            var items = new Control[] { path, copy, copyName, copyValue, details }.Select(item => BoundsIn(item, pathBar)).ToArray();
            var row = new Rect(pathBar.Bounds.Size);
            Assert.All(items, item =>
            {
                Assert.True(row.Inflate(0.25).Contains(item), $"Footer item {item} is outside {row}.");
                Assert.InRange(Math.Abs(item.Center.Y - row.Center.Y), 0, 1);
            });
            for (var i = 1; i < items.Length; i++)
            {
                Assert.True(items[i - 1].Right < items[i].Left);
            }
            Assert.InRange(items[^1].Right - pathBar.Bounds.Width, -1, 0.5);
            Assert.True(BoundsIn(list, inspector).Bottom <= BoundsIn(pathBar, inspector).Top);
        }

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }

    [AvaloniaFact]
    public async Task ACollectionKeyDoesNotMasqueradeAsTheEquallyNamedSummaryProperty()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(shell.Window);
        var path = inspector.FindControl<TextBlock>("InspectorSelectedPath")!;
        var copy = inspector.FindControl<Button>("InspectorCopyPathButton")!;
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var target = new InspectorTargetViewModel("Dictionary", new OrderedDictionary { ["Count"] = 1 },
            "Output", "Fixture", "Dictionary");
        runspace.InspectorTargets.Add(target);
        runspace.SelectedInspectorTarget = target;
        runspace.InspectorSearchText = "Count";
        await UiTestHost.WaitForAsync(() => list.SelectedItem is PropertyEntryViewModel { Name: "Count" } &&
            path.Text == "$.Count");
        var key = Assert.Single(Assert.Single(runspace.PropertyTree).Children);
        Assert.Null(runspace.SelectedPropertyNode);
        Click(shell.Window, copy);
        Assert.Equal("$.Count", await shell.Window.Clipboard!.TryGetTextAsync());

        runspace.SelectedPropertyNode = key;
        Assert.Equal("$['Count']", path.Text);
        Click(shell.Window, copy);
        Assert.Equal("$['Count']", await shell.Window.Clipboard!.TryGetTextAsync());

        runspace.SelectedInspectorTarget = null;
        await UiTestHost.WaitForAsync(() => path.Text == "No path" && !copy.IsEffectivelyEnabled);
    }

    private static Rect BoundsIn(Control control, Visual ancestor) =>
        new(control.TranslatePoint(default, ancestor)!.Value, control.Bounds.Size);

    private static void Click(TopLevel window, Control control)
    {
        var point = BoundsIn(control, window).Center;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }
}
