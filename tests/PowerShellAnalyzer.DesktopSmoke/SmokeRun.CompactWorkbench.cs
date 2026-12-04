using Avalonia;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using LiveChartsCore.SkiaSharpView.Avalonia;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyCompactWorkbenchAsync(MainWindow window, MainWindowViewModel vm, RunspaceTabViewModel runspace)
    {
        const double tolerance = 1.5;
        var layouts = new List<object>();
        _report["CompactLayouts"] = layouts;
        Stage("Open a nested Explorer file and populate the Results and Properties panes");
        var project = Directory.CreateDirectory(Path.Combine(scratch, "Relay workspace")).FullName;
        var scripts = Directory.CreateDirectory(Path.Combine(project, "Survey scripts")).FullName;
        var path = Path.Combine(scripts, "01 Coastal relay survey [station readings].ps1");
        const string script = """
            #region @1 Coastal stations
            [pscustomobject]@{ Station = 'North Beacon'; Zone = 'Harbor'; SignalDb = -38; Band = 'VHF' }
            [pscustomobject]@{ Station = 'Pilot Pier'; Zone = 'Harbor'; SignalDb = -62; Band = 'UHF' }
            [pscustomobject]@{ Station = 'Alder Point'; Zone = 'Coast'; SignalDb = -47; Band = 'VHF' }
            #endregion
            """;
        await File.WriteAllTextAsync(path, script);
        await vm.OpenFolderAsync(project);
        var tree = FindByName<TreeView>(window, "SidebarExplorerTree");
        vm.FileExplorerItems.Single(item => item.FullPath == scripts).IsExpanded = true;
        TreeViewItem? fileRow = null;
        await WaitUntilAsync(() => (fileRow = tree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(row =>
            row.Bounds.Height > 0 && row.DataContext is FileExplorerItemViewModel item && item.FullPath == path)) is not null);
        tree.SelectedItem = fileRow!.DataContext;
        window.Activate();
        Require(fileRow.Focus(), "Explorer could not focus its nested file.");
        Press(fileRow, Key.Enter, PhysicalKey.Enter);
        await WaitUntilAsync(() => vm.SelectedDocument?.SourcePath == path, () => "Explorer Enter did not open the selected script.");
        var document = vm.SelectedDocument!;
        document.Text += "\n# Unsaved calibration notes";
        var draft = document.Text;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        var input = FindById<TextBox>(window, "PsaConsoleInput");
        Peer<IValueProvider>(input).SetValue(script);
        Invoke(FindById<Button>(window, "PsaConsoleRun"));
        await WaitUntilAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 3);
        runspace.SetResultGroupingKeys(["Zone"]);
        await WaitUntilAsync(() => runspace.GroupedResultsTreeSource?.Items.Any(row => row.GroupKey == "Harbor") == true);
        var source = runspace.GroupedResultsTreeSource!;
        var groupIndex = source.Items.ToList().FindIndex(row => row.GroupKey == "Harbor");
        source.Expand(new IndexPath(groupIndex));
        source.RowSelection!.SelectedIndex = new IndexPath(groupIndex, 0);
        await WaitUntilAsync(() => runspace.SelectedResultRow?["Station"] == "North Beacon" && runspace.CurrentInspectorRawValue is not null &&
            runspace.InspectorEntries.Any(entry => entry is { Name: "SignalDb", DisplayValue: "-38" }));
        var selectedResult = runspace.CurrentInspectorRawValue;
        var selectedFile = tree.SelectedItem;
        var execution = runspace.LatestExecutionRequestId;
        var root = FindByName<Grid>(window, "RootWorkbenchGrid");
        var center = FindByName<Grid>(window, "CenterWorkbenchGrid");
        var selector = FindByName<ComboBox>(window, "InspectorTargetPicker");
        var propertyFilter = FindByName<TextBox>(window, "InspectorPropertyFilter");
        var toolbar = FindByName<Grid>(window, "ResultsExplorerToolbar");
        var group = FindByName<ComboBox>(window, "ResultGroupingComboBox");
        var sort = FindByName<ComboBox>(window, "ResultSortComboBox");
        var hierarchy = FindByName<ToggleButton>(window, "ResultHierarchicalToggle");
        var results = FindByName<TreeDataGrid>(window, "ResultsTreeGrid");
        var editor = FindByName<TextEditor>(window, "Editor");
        var filter = FindByName<Button>(window, "ResultFilterButton");
        var columns = FindByName<Button>(window, "ResultColumnChooserButton");
        var explorer = FindByName<Button>(window, "ExplorerToolbarButton");
        var properties = FindByName<Button>(window, "PropertiesToolbarButton");
        Control[] resultActions = [group, sort, hierarchy, filter, columns];

        Stage("Resize Explorer and Properties through their splitter controls");
        window.SetSidebarPaneWidth(226);
        window.SetInspectorPaneWidth(260);
        await ResizeAsync(1040, 690);
        var sidebar = FindByName<GridSplitter>(window, "SidebarSplitter");
        var inspector = FindByName<GridSplitter>(window, "InspectorSplitter");
        var oldTree = tree.Bounds.Width;
        Require(sidebar.Focus(), "The Explorer splitter did not take keyboard focus.");
        Press(sidebar, Key.Right, PhysicalKey.ArrowRight);
        await WaitUntilAsync(() => tree.Bounds.Width > oldTree + 1, () => "The Explorer splitter did not grow the tree.");
        var wideTree = tree.Bounds.Width;
        var oldPicker = selector.Bounds.Width;
        Require(inspector.Focus(), "The Properties splitter did not take keyboard focus.");
        Press(inspector, Key.Left, PhysicalKey.ArrowLeft);
        await WaitUntilAsync(() => selector.Bounds.Width > oldPicker + 1, () => "The Properties splitter did not grow its inputs.");
        var widePicker = selector.Bounds.Width;
        CheckLayout("wide");

        Stage("Verify compact geometry, hit targets, and selection at the minimum window size");
        await ResizeAsync(window.MinWidth, window.MinHeight);
        await WaitUntilAsync(() => toolbar.Classes.Contains("compact-actions") && tree.Bounds.Width < wideTree &&
            selector.Bounds.Width < widePicker, () => "Shrinking the window did not compress the workbench panes.");
        CheckLayout("minimum");
        await CaptureAsync(window, "native-compact-workbench.png");
        foreach (var control in resultActions.Append(selector).Append(propertyFilter)
            .Append(FindByName<Button>(window, "ExplorerQuickOpenButton")).Append(explorer).Append(properties))
            await CheckHitAsync(control);
        var tabs = FindByName<ScrollViewer>(window, "DocumentTabViewport");
        var viewport = BoundsOf(tabs);
        var hiddenHeader = tabs.GetVisualDescendants().OfType<TabItem>().Single(tab => !tab.IsSelected);
        var hiddenBounds = BoundsOf(hiddenHeader);
        Require(hiddenBounds.Left < viewport.Left - tolerance && hiddenBounds.Right > viewport.Left + tolerance &&
            !hiddenHeader.IsHitTestVisible && hiddenHeader.Clip?.Bounds.Width == 0,
            "The compact document strip exposed a partial inactive header.");
        var activeHeader = tabs.GetVisualDescendants().OfType<TabItem>().Single(tab => tab.IsSelected);
        await CheckHitAsync(FindByName<Button>(activeHeader, "DocumentCloseButton"));

        filter.Flyout!.ShowAt(filter);
        var workspace = FindByName<RunspaceWorkspaceView>(window, "RunspaceWorkspace");
        var query = workspace.FindControl<TextBox>("ResultFilterInput")!;
        await WaitUntilAsync(() => filter.Flyout.IsOpen && query.IsEffectivelyVisible);
        Peer<IValueProvider>(query).SetValue("North Beacon");
        var applyFilter = workspace.FindControl<Button>("ResultFilterApply")!;
        await WaitUntilAsync(() => applyFilter.IsEffectivelyEnabled);
        Invoke(applyFilter);
        await WaitUntilAsync(() => !filter.Flyout.IsOpen && runspace.GroupedFilter?.Query == "North Beacon" &&
            runspace.VisibleResultRows.Count == 1);
        CheckIdentity();

        Stage("Collapse both rails, restore them, and widen back to the saved proportions");
        var twoRails = center.Bounds.Width;
        Invoke(explorer);
        await WaitUntilAsync(() => !tree.IsEffectivelyVisible && center.Bounds.Width > twoRails + 80);
        Invoke(properties);
        await WaitUntilAsync(() => !selector.IsEffectivelyVisible && Math.Abs(center.Bounds.Width - root.Bounds.Width) <= tolerance);
        await CaptureAsync(window, "native-compact-workbench-reclaimed.png");
        Invoke(properties);
        Invoke(explorer);
        await WaitUntilAsync(() => tree.IsEffectivelyVisible && selector.IsEffectivelyVisible &&
            Math.Abs(center.Bounds.Width - twoRails) <= tolerance);
        await ResizeAsync(1040, 690);
        await WaitUntilAsync(() => Math.Abs(tree.Bounds.Width - wideTree) <= tolerance &&
            Math.Abs(selector.Bounds.Width - widePicker) <= tolerance);
        CheckLayout("restored");
        await CaptureAsync(window, "native-compact-workbench-restored.png");
        Require(await File.ReadAllTextAsync(path) == script, "Explorer or layout actions wrote the dirty draft to disk.");
        _report["CompactWorkflow"] = new { ExplorerFile = Path.GetFileName(path), Result = "North Beacon", SignalDb = -38,
            Filter = runspace.GroupedFilter?.Query, PartialDocumentTabMasked = true, BothRailsReclaimed = true,
            DraftPreserved = true, SameExecution = true };
        await ResizeAsync(window.MinWidth, window.MinHeight);
        await VerifyNativeObjectSearchAsync(window, runspace, selector);
        await VerifyNativeCompactChartAsync(window, vm);

        async Task ResizeAsync(double width, double height)
        {
            window.Width = width;
            window.Height = height;
            await WaitUntilAsync(() => Math.Abs(window.ClientSize.Width - width) <= tolerance &&
                Math.Abs(window.ClientSize.Height - height) <= tolerance && center.Bounds.Width > 0,
                () => $"Native client area {window.ClientSize} did not resize to {width}x{height}.");
        }

        void CheckLayout(string name)
        {
            var code = BoundsOf(editor);
            var command = BoundsOf((Control)input.Parent!);
            var pick = BoundsOf(selector);
            var property = BoundsOf(propertyFilter);
            var left = BoundsOf(tree);
            var right = BoundsOf(FindByName<Border>(window, "InspectorPane"));
            var middle = BoundsOf(center);
            Require(left.Right <= middle.Left + tolerance && middle.Right <= right.Left + tolerance, "The workbench panes overlapped.");
            Require(Math.Abs(pick.Left - property.Left) <= tolerance && Math.Abs(pick.Width - property.Width) <= tolerance,
                $"Inspector picker {pick} and filter {property} did not align.");
            Require(Math.Abs(code.Left - command.Left) <= tolerance && Math.Abs(code.Right - command.Right) <= tolerance,
                $"The editor {code} and command bar {command} did not align.");
            Require(input.Bounds.Width >= command.Width / 2, $"The command input has only {input.Bounds.Width:0.#} of {command.Width:0.#} DIP.");
            foreach (var tool in resultActions)
            {
                var bounds = BoundsOf(tool);
                Require(bounds.Width > 12 && bounds.Left >= middle.Left - tolerance && bounds.Right <= middle.Right + tolerance,
                    $"Results control {tool.Name} ({bounds}) was clipped outside the center ({middle}).");
            }
            Require(results.IsEffectivelyVisible && results.Bounds.Height > 32, "The compact Results grid had no usable rows.");
            CheckIdentity();
            layouts.Add(new { name, Width = window.ClientSize.Width, Height = window.ClientSize.Height, window.RenderScaling,
                Explorer = left.Width, Center = middle.Width, Inspector = right.Width, Picker = pick.Width,
                PropertyFilter = property.Width, ResultsToolbar = toolbar.Bounds.Width, CommandInput = input.Bounds.Width });
        }

        void CheckIdentity() => Require(ReferenceEquals(selectedResult, runspace.CurrentInspectorRawValue) &&
            runspace.SelectedResultRow?["Station"] == "North Beacon" && ReferenceEquals(tree.SelectedItem, selectedFile) &&
            ReferenceEquals(document, vm.SelectedDocument) && document.IsDirty && document.Text == draft &&
            runspace.LatestExecutionRequestId == execution, "Layout or filtering changed the selected file, object, draft, or execution.");

        Rect BoundsOf(Control control) => new(control.TranslatePoint(default, window) ??
            throw new InvalidOperationException($"{control.Name} was detached from the native window."), control.Bounds.Size);

        async Task CheckHitAsync(Control control)
        {
            var bounds = BoundsOf(control);
            await WaitUntilAsync(() =>
            {
                var hit = window.InputHitTest(bounds.Center);
                return ReferenceEquals(hit, control) || hit is Visual visual && visual.GetVisualAncestors().Contains(control);
            }, () =>
            {
                var hit = window.InputHitTest(bounds.Center);
                var ancestry = hit is Visual visual
                    ? string.Join(" -> ", visual.GetVisualAncestors().Prepend(visual)
                        .Select(item => $"{item.GetType().Name}:{(item as Control)?.Name}"))
                    : hit?.GetType().Name;
                return $"'{control.Name}' at {bounds} could not be hit; actual target {ancestry}.";
            });
        }
    }

    private async Task VerifyNativeCompactChartAsync(MainWindow window, MainWindowViewModel owner)
    {
        Stage("Render the compact Chart and reveal its captured output");
        var previous = owner.SelectedRunspace;
        await owner.NewRunspaceCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => owner.SelectedRunspace is { IsStartingProfile: false, IsBusy: false } tab && !ReferenceEquals(tab, previous));
        var runspace = owner.SelectedRunspace!;
        var input = FindById<TextBox>(window, "PsaConsoleInput");
        Peer<IValueProvider>(input).SetValue("""
            1..6 | ForEach-Object { [pscustomobject]@{ Name = ('Relay {0:D2}' -f $_); Signal = 10 + $_ } } |
                Out-PSAChart
            """);
        var run = FindById<Button>(window, "PsaConsoleRun");
        await WaitUntilAsync(() => run.IsEffectivelyEnabled);
        Invoke(run);
        await WaitUntilAsync(() => !runspace.IsBusy && runspace.ChartDataRows.Count == 6);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Chart;
        var plot = await FindChartControlAsync<CartesianChart>("VerticalChartPlot");
        await WaitUntilAsync(() => plot.IsEffectivelyVisible && plot.CoreChart.DrawMarginSize is { Width: >= 30, Height: >= 20 } &&
            plot.CoreCanvas.DrawablesCount > 0,
            () => $"The compact Chart did not render: plot {plot.Bounds}, draw area {plot.CoreChart.DrawMarginSize}.");
        await CaptureAsync(window, "native-compact-chart.png");

        var tabs = FindByName<TabControl>(window, "ChartViews");
        tabs.SelectedIndex = 1;
        var data = await FindChartControlAsync<DataGrid>("ChartDataGrid");
        await WaitUntilAsync(() => data.IsEffectivelyVisible && data.Bounds.Height > 40 &&
            data.GetVisualDescendants().OfType<DataGridRow>().Count(row => row.IsEffectivelyVisible && row.Bounds.Height > 0) >= 2);
        data.SelectedIndex = 1;
        var reveal = FindByName<Button>(window, "RevealChartSourceButton");
        await WaitUntilAsync(() => reveal.IsEffectivelyEnabled && runspace.SelectedChartDataRow is { OutputNumber: 2, Value: 12 });
        var execution = runspace.LatestExecutionRequestId;
        Invoke(reveal);
        await WaitUntilAsync(() => runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.ResultsExplorer &&
            runspace.SelectedResultRow?["Name"] == "Relay 02");
        Require(runspace.LatestExecutionRequestId == execution && ReferenceEquals(owner.SelectedRunspace, runspace),
            "Revealing the Chart point replayed or switched its runspace.");
        _report["CompactChart"] = new { DataRows = 6, Source = "Relay 02", Value = 12, WithoutReplay = true };

        async Task<T> FindChartControlAsync<T>(string name) where T : Control
        {
            T? control = null;
            await WaitUntilAsync(() => (control = window.GetVisualDescendants().OfType<T>()
                .SingleOrDefault(item => item.Name == name && item.IsEffectivelyVisible)) is not null,
                () => $"The Chart did not realize {name} for {runspace.SelectedChartType}.");
            return control!;
        }
    }

    private async Task VerifyNativeObjectSearchAsync(MainWindow window, RunspaceTabViewModel runspace, ComboBox selector)
    {
        Stage("Search a large object capture while leaving Properties on its original object");
        var input = FindById<TextBox>(window, "PsaConsoleInput");
        Peer<IValueProvider>(input).SetValue("""
            foreach ($i in 1..2048) {
                $side = if ($i % 2 -eq 0) { 'west' } else { 'east' }
                [pscustomobject]@{ Name = 'Relay {0} {1:0000}' -f $side, $i; Reading = $i * 10 }
            }
            """);
        Invoke(FindById<Button>(window, "PsaConsoleRun"));
        await WaitUntilAsync(() => !runspace.IsBusy && runspace.InspectorTargets.Count == 2048 &&
            runspace.CurrentInspectorSnapshot is { IsPreview: false });
        var first = runspace.SelectedInspectorTarget;
        Require(selector.Focus(), "Could not focus the native inspection target field.");
        Press(selector, Key.Space, PhysicalKey.Space, KeyModifiers.Control);
        var picker = await GetDialogAsync<InspectorObjectPickerWindow>(window);
        var query = FindByName<TextBox>(picker, "InspectorObjectQuery");
        var rows = FindByName<ListBox>(picker, "InspectorObjectMatches");
        await WaitUntilAsync(() => query.IsFocused && rows.ItemCount == 2048 && rows.ContainerFromIndex(0) is { Bounds.Height: > 0 });
        var visible = rows.GetVisualDescendants().OfType<ListBoxItem>().Count(row => row.IsEffectivelyVisible);
        Require(visible is > 0 and <= 48, "Find Object did not virtualize the native list.");
        Peer<IValueProvider>(query).SetValue("west relay output pscustomobject");
        await WaitUntilAsync(() => rows.ItemCount == 1024);
        Require(ReferenceEquals(first, runspace.SelectedInspectorTarget), "Filtering changed the object shown in Properties.");
        await CaptureAsync(picker, "native-inspector-find-object.png");
        Peer<IValueProvider>(query).SetValue("#2040");
        await WaitUntilAsync(() => rows.ItemCount == 1 && FindByName<Button>(picker, "InspectorObjectAccept").IsEffectivelyEnabled);
        var scale = picker.RenderScaling;
        Press(query, Key.Enter, PhysicalKey.Enter);
        await WaitUntilAsync(() => !picker.IsVisible && runspace.SelectedInspectorTarget?.PickerOrdinal == 2040 &&
            runspace.InspectorEntries.Any(entry => entry is { Name: "Reading", DisplayValue: "20400" }));
        _report["InspectorObjectSearch"] = new { Captures = 2048, VisibleContainers = visible, WestMatches = 1024,
            SelectedOrdinal = 2040, Reading = 20400, DialogScale = scale };
    }
}
