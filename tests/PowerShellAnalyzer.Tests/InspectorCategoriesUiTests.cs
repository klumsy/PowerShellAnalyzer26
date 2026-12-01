using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorCategoriesUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BatchCategoryDisclosureAndCountsUseOnlyTheCurrentCapture(bool docked)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var view = new CategoryWorkbench(shell);
        var window = view.Window;
        if (docked)
        {
            window.Width = 1040;
            window.Height = 780;
        }
        var runspace = await view.RunAsync("""
            Add-Type -TypeDefinition @'
            using System.ComponentModel;
            public sealed class CategoryDisclosureFixture {
                [Category("Telemetry readings from the north station")] public int Rate => 42;
                [Category("Identity")] public string Station => "North Array";
            }
            '@
            $global:categoryGetterCalls = 0
            $item = [CategoryDisclosureFixture]::new()
            $item | Add-Member NoteProperty Operator 'North Desk'
            $item | Add-Member ScriptProperty Deferred { $global:categoryGetterCalls++; 99 }
            $item
            """, 4);
        await UiTestHost.WaitForAsync(() => runspace.CurrentInspectorSnapshot is { IsPreview: false } && runspace.InspectionRequest is null);
        var snapshot = runspace.CurrentInspectorSnapshot;
        var target = runspace.SelectedInspectorTarget;
        var session = Assert.IsType<PowerShellSession>(runspace.Session);
        var originalCalls = session.NativeRunspace.SessionStateProxy.GetVariable("categoryGetterCalls");
        if (docked)
        {
            runspace.PreferredOutputPropertiesWidth = 220;
            var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
            var dock = workspace.FindControl<Border>("OutputPropertiesPane")!;
            view.Click(workspace.FindControl<ToggleButton>("DockPropertiesButton")!);
            await UiTestHost.WaitForAsync(() => dock.IsEffectivelyVisible && dock.Bounds.Width == 220 && dock.IsVisualAncestorOf(view.Inspector));
        }

        await OpenLayoutMenu();
        Assert.False(view.Choice("Expand All Categories").IsEffectivelyVisible);
        view.Click(view.Choice("Categorized"));
        const string telemetry = "Telemetry readings from the north station";
        await view.WaitForRowsAsync("#Identity", "Station", "#" + telemetry, "Rate", "#Misc", "Operator", "Deferred");
        AssertCount(telemetry, "1", "1 property");
        AssertCount("Misc", "2", "2 properties");
        view.Click(view.Row("Operator"));
        Assert.Equal("$.Operator", runspace.SelectedPropertyPath);
        await OpenLayoutMenu();
        Assert.False(view.Choice("Expand All Categories").IsEffectivelyEnabled);
        Assert.True(view.Choice("Collapse All Categories").IsEffectivelyEnabled);
        view.Click(view.Choice("Collapse All Categories"));
        await view.WaitForRowsAsync("#Identity", "#" + telemetry, "#Misc");
        AssertCount("Misc", "2", "2 properties");
        Assert.Null(runspace.SelectedPropertyPath);
        Assert.False(view.Inspector.FindControl<Button>("InspectorCopyValueButton")!.IsEffectivelyEnabled);
        if (!docked)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-category-counts-700.png", shell.ContentRoot)));
        }
        await OpenLayoutMenu();
        var stale = view.Choice("Expand All Categories");
        Assert.True(stale.IsEffectivelyEnabled);
        Assert.False(view.Choice("Collapse All Categories").IsEffectivelyEnabled);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window,
            docked ? "inspector-categories-batch-docked.png" : "inspector-categories-batch-700.png", shell.ContentRoot)));

        // Even if the original filter is restored while a menu is open, it does not own the new projection.
        runspace.InspectorSearchText = "North Desk";
        runspace.InspectorSearchText = "";
        stale.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.All(runspace.InspectorSheetItems.OfType<InspectorCategoryHeader>(), header => Assert.False(header.IsExpanded));
        view.Layout.Flyout!.Hide();

        Assert.True(view.Filter.Focus());
        window.KeyTextInput("North Desk");
        await view.WaitForRowsAsync("#Misc", "Operator");
        AssertCount("Misc", "1", "1 matching property");
        await OpenLayoutMenu();
        Assert.False(view.Choice("Expand All Categories").IsEffectivelyEnabled);
        Assert.False(view.Choice("Collapse All Categories").IsEffectivelyEnabled);
        view.Layout.Flyout!.Hide();
        Assert.True(view.Filter.Focus());
        view.Press(Key.Escape, PhysicalKey.Escape);
        await view.WaitForRowsAsync("#Identity", "#" + telemetry, "#Misc");

        Assert.True(view.Row("#Misc").Focus(NavigationMethod.Tab));
        view.Press(Key.Right, PhysicalKey.ArrowRight);
        await view.WaitForRowsAsync("#Identity", "#" + telemetry, "#Misc", "Operator", "Deferred");
        await UiTestHost.WaitForAsync(() => view.Row("#Misc").IsFocused);
        Assert.Null(runspace.SelectedPropertyPath);
        view.Press(Key.Left, PhysicalKey.ArrowLeft);
        await view.WaitForRowsAsync("#Identity", "#" + telemetry, "#Misc");
        await UiTestHost.WaitForAsync(() => view.Row("#Misc").IsFocused);
        await OpenLayoutMenu();
        view.Click(view.Choice("Expand All Categories"));
        await view.WaitForRowsAsync("#Identity", "Station", "#" + telemetry, "Rate", "#Misc", "Operator", "Deferred");
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
        Assert.Same(target, runspace.SelectedInspectorTarget);
        Assert.Null(runspace.SelectedPropertyPath);
        Assert.Equal(originalCalls, session.NativeRunspace.SessionStateProxy.GetVariable("categoryGetterCalls"));

        async Task OpenLayoutMenu()
        {
            await UiTestHost.WaitForAsync(() => view.Layout.Flyout?.IsOpen == false);
            view.Click(view.Layout);
            await view.WaitForMenuAsync();
        }

        void AssertCount(string category, string text, string accessible)
        {
            var row = view.Row("#" + category);
            var count = UiTestHost.FindRequiredDescendant<TextBlock>(row, "InspectorCategoryCount");
            Assert.Equal(text, count.Text);
            Assert.Equal(accessible, AutomationProperties.GetName(count));
            Assert.True(view.Bounds(row).Contains(view.Bounds(count)));
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PropertySheetPagesThroughFocusedRows(bool categorized)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var view = new CategoryWorkbench(shell);
        var runspace = await view.RunAsync("""
            $data = [ordered]@{}
            1..64 | ForEach-Object { $data[('Field{0:00}' -f $_)] = "Reading $_" }
            [pscustomobject]$data
            """, 64);
        await UiTestHost.WaitForAsync(() => runspace.CurrentInspectorSnapshot is { IsPreview: false } &&
            runspace.InspectionRequest is null);
        if (categorized)
        {
            view.Click(view.Layout);
            await view.WaitForMenuAsync();
            view.Click(view.Choice("Categorized"));
            await UiTestHost.WaitForAsync(() => runspace.IsInspectorCategorized);
        }

        var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(view.List, "PART_ContentPresenter");
        var first = runspace.InspectorEntries[0];
        var target = runspace.SelectedInspectorTarget;
        var snapshot = runspace.CurrentInspectorSnapshot;
        await UiTestHost.WaitForAsync(() => view.TryRow(first.Name) is { Bounds.Height: > 0 });
        if (categorized)
        {
            Assert.True(view.Row("#Misc").Focus(NavigationMethod.Tab));
        }
        else
        {
            view.Click(view.Row(first.Name));
        }

        view.Press(Key.PageDown, PhysicalKey.PageDown);
        await SettleAsync();
        var paged = Assert.IsType<PropertyEntryViewModel>(view.List.SelectedItem);
        var last = runspace.InspectorEntries[^1];
        Assert.NotSame(first, paged);
        Assert.NotSame(last, paged);
        Assert.True(view.Bounds(view.Row(paged.Name)).Top > view.Bounds(viewport).Top);
        AssertSelected(paged);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(view.Window,
            $"inspector-paging-{(categorized ? "categorized" : "flat")}.png", shell.ContentRoot)));

        view.Press(Key.C, PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal(paged.DisplayValue, await view.Window.Clipboard!.TryGetTextAsync());

        view.Press(Key.Enter, PhysicalKey.Enter);
        var editor = Assert.Single(view.Row(paged.Name).GetVisualDescendants().OfType<TextBox>(),
            textBox => textBox.Classes.Contains("inspector-text-editor"));
        await UiTestHost.WaitForAsync(() => editor.IsFocused);
        view.Window.KeyTextInput("unsaved draft");
        view.Press(Key.PageDown, PhysicalKey.PageDown);
        await SettleAsync();
        Assert.True(editor.IsFocused && paged.IsEditing);
        Assert.Equal("unsaved draft", editor.Text);
        Assert.Same(paged, runspace.ActiveInspectorEntry);
        view.Press(Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => view.TryRow(paged.Name) is { IsFocused: true });
        AssertSelected(paged);

        for (var page = 0; page < 64 && !ReferenceEquals(view.List.SelectedItem, last); page++)
        {
            view.Press(Key.PageDown, PhysicalKey.PageDown);
            await SettleAsync();
        }
        AssertSelected(last);
        view.Press(Key.PageUp, PhysicalKey.PageUp);
        await SettleAsync();
        var previous = Assert.IsType<PropertyEntryViewModel>(view.List.SelectedItem);
        Assert.NotSame(last, previous);
        AssertSelected(previous);

        if (categorized)
        {
            for (var page = 0; page < 64 && view.TryRow("#Misc")?.IsFocused != true; page++)
            {
                previous = Assert.IsType<PropertyEntryViewModel>(view.List.SelectedItem);
                view.Press(Key.PageUp, PhysicalKey.PageUp);
                await SettleAsync();
            }
            Assert.True(view.Row("#Misc").IsFocused);
            Assert.True(view.Bounds(viewport).Contains(view.Bounds(view.Row("#Misc"))));
            Assert.Same(previous, runspace.ActiveInspectorEntry);
            Assert.Same(previous, view.List.SelectedItem);
            await view.Window.Clipboard!.SetTextAsync("category sentinel");
            view.Press(Key.C, PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
            Assert.Equal("category sentinel", await view.Window.Clipboard!.TryGetTextAsync());
        }

        void AssertSelected(PropertyEntryViewModel entry)
        {
            var row = view.Row(entry.Name);
            Assert.True(row.IsFocused && row.IsSelected);
            Assert.True(view.Bounds(viewport).Contains(view.Bounds(row)));
            Assert.Same(entry, runspace.ActiveInspectorEntry);
            Assert.Equal("$." + entry.Name, runspace.SelectedPropertyPath);
            Assert.Same(target, runspace.SelectedInspectorTarget);
            Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
        }

        static Task SettleAsync() => Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background).GetTask();
    }

    [AvaloniaFact]
    public async Task CompactCategoriesPreserveRealSelectionAndRunspaceState()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var view = new CategoryWorkbench(shell);
        var first = await view.RunAsync("""
            Add-Type -TypeDefinition @'
            using System.ComponentModel;
            public sealed class InspectorCategoryFixture {
                [Category("Telemetry")] public int Rate => 42;
                [Category("Identity")] public string Station => "North Array";
            }
            '@
            $item = [InspectorCategoryFixture]::new()
            $item | Add-Member NoteProperty Operator 'North Desk'
            $item
            """, 3);
        await view.WaitForRowsAsync("Operator", "Rate", "Station");
        var source = first.CurrentInspectorSnapshot;
        var target = first.SelectedInspectorTarget;
        view.Click(view.Row("Operator"));
        var selected = first.SelectedInspectorEntry;

        Assert.Equal(new Size(700, 560), view.Window.ClientSize);
        Assert.Equal(220, view.Window.FindControl<Border>("InspectorPane")!.Bounds.Width);
        var sort = view.Inspector.FindControl<Button>("InspectorNameSortButton")!;
        var grip = view.Inspector.FindControl<Border>("InspectorColumnDivider")!;
        Assert.Equal("Property layout", AutomationProperties.GetName(view.Layout));
        Assert.True(view.Bounds(sort).Right <= view.Bounds(grip).Left + 0.5);
        Assert.True(view.Bounds(grip).Right <= view.Bounds(view.Layout).Left + 0.5);
        Assert.InRange(view.Layout.Bounds.Width, 19, 21);
        Assert.InRange(view.Layout.Bounds.Height, 19, 21);
        Assert.Equal(view.Bounds(sort).Top, view.Bounds(view.Layout).Top, 1);

        Assert.True(grip.Focus(NavigationMethod.Tab));
        view.Press(Key.Tab, PhysicalKey.Tab);
        Assert.True(view.Layout.IsFocused);
        view.Press(Key.Space, PhysicalKey.Space);
        await view.WaitForMenuAsync();
        var categorized = view.Choice("Categorized");
        Assert.True(view.Choice("Flat").IsChecked);
        for (var i = 0; i < 3 && !categorized.IsFocused; i++)
        {
            view.Press(Key.Down, PhysicalKey.ArrowDown);
        }
        Assert.True(categorized.IsFocused);
        view.Press(Key.Enter, PhysicalKey.Enter);
        await view.WaitForRowsAsync("#Identity", "Station", "#Telemetry", "Rate", "#Misc", "Operator");
        Assert.Same(source, first.CurrentInspectorSnapshot);
        Assert.Same(target, first.SelectedInspectorTarget);
        Assert.Same(selected, view.List.SelectedItem);
        Assert.Equal("$.Operator", first.SelectedPropertyPath);
        Assert.Equal("North Desk", first.SelectedPropertyValue);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(view.Window, "inspector-categorized-700.png", shell.ContentRoot)));

        // Clicking a disclosure must not choose another object, property, or tree path.
        view.Click(view.Disclosure("Identity"));
        await view.WaitForRowsAsync("#Identity", "#Telemetry", "Rate", "#Misc", "Operator");
        Assert.Same(selected, view.List.SelectedItem);
        Assert.Equal("$.Operator", first.SelectedPropertyPath);
        Assert.True(view.Row("Operator").Focus(NavigationMethod.Tab));
        view.Press(Key.C, PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal("North Desk", await view.Window.Clipboard!.TryGetTextAsync());

        // Filtering temporarily reveals matches without changing the collapse preference.
        Assert.True(view.Filter.Focus());
        view.Window.KeyTextInput("Station");
        await view.WaitForRowsAsync("#Identity", "Station");
        Assert.Null(first.SelectedPropertyPath);
        Assert.False(view.Disclosure("Identity").IsEnabled);
        view.Press(Key.Escape, PhysicalKey.Escape);
        await view.WaitForRowsAsync("#Identity", "#Telemetry", "Rate", "#Misc", "Operator");
        Assert.Null(view.List.SelectedItem);
        Assert.Null(first.SelectedPropertyPath);

        // A category is reachable from the real row above it with the arrow keys.
        view.Click(view.Row("Rate"));
        view.Press(Key.Down, PhysicalKey.ArrowDown);
        Assert.True(view.Row("#Misc").IsFocused);
        await UiTestHost.WaitForAsync(() => view.Row("Rate").IsSelected);
        Assert.True(view.Row("#Misc").IsFocused);
        view.Press(Key.Space, PhysicalKey.Space);
        await view.WaitForRowsAsync("#Identity", "#Telemetry", "Rate", "#Misc");
        await UiTestHost.WaitForAsync(() => view.Row("#Misc").IsFocused);
        Assert.Equal("$.Rate", first.SelectedPropertyPath);
        await view.Window.Clipboard!.SetTextAsync("unchanged");
        view.Press(Key.C, PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal("unchanged", await view.Window.Clipboard!.TryGetTextAsync());
        view.Press(Key.N, PhysicalKey.N, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal("unchanged", await view.Window.Clipboard!.TryGetTextAsync());
        view.Press(Key.Enter, PhysicalKey.Enter);
        await view.WaitForRowsAsync("#Identity", "#Telemetry", "Rate", "#Misc", "Operator");

        await shell.ViewModel.NewRunspaceCommand.ExecuteAsync(null);
        var second = await view.RunAsync("[pscustomobject]@{ Station = 'South Desk' }", 1);
        await view.WaitForRowsAsync("Station");
        Assert.False(second.IsInspectorCategorized);
        shell.ViewModel.SelectedRunspace = first;
        await view.WaitForRowsAsync("#Identity", "#Telemetry", "Rate", "#Misc", "Operator");
        Assert.True(first.IsInspectorCategorized);
        Assert.Same(target, first.SelectedInspectorTarget);
        Assert.Same(source, first.CurrentInspectorSnapshot);

        // The Name header itself also opens the layout menu without changing its sort order.
        view.Click(sort, MouseButton.Right);
        await view.WaitForMenuAsync();
        Assert.True(view.Choice("Categorized").IsChecked);
        view.Click(view.Choice("Flat"));
        await view.WaitForRowsAsync("Operator", "Rate", "Station");
        Assert.Equal(InspectorNameOrder.Captured, first.InspectorNameOrder);
    }

    [AvaloniaFact]
    public async Task CategorizedMiscKeepsExplicitReadSelectedAndCapturedCopyOnTheSamePath()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var view = new CategoryWorkbench(shell);
        var runspace = await view.RunAsync("""
            Update-TypeData -TypeName PSA.CategoryRead -DefaultDisplayPropertySet Name -Force
            $item = [pscustomobject]@{ PSTypeName = 'PSA.CategoryRead' }
            $item | Add-Member ScriptProperty Reading { '42.5 V' }
            $item | Add-Member NoteProperty Name 'North'
            $item | Add-Member ScriptProperty Unread { throw 'Should stay deferred' }
            $item
            """, 3);
        var before = runspace.CurrentInspectorSnapshot;
        await view.WaitForRowsAsync("Reading", "Name", "Unread");
        view.Click(view.Layout);
        await view.WaitForMenuAsync();
        view.Click(view.Choice("Categorized"));
        await view.WaitForRowsAsync("#Misc", "Reading", "Name", "Unread");
        Assert.Same(before, runspace.CurrentInspectorSnapshot);

        view.Click(view.Row("Reading"));
        var read = view.Inspector.FindControl<Button>("InspectorReadSelectedButton")!;
        await UiTestHost.WaitForAsync(() => read.IsEffectivelyVisible && read.Bounds.Width > 0);
        var owner = runspace.SelectedInspectorTarget;
        var deferred = runspace.ActiveInspectorEntry;
        view.Press(Key.Up, PhysicalKey.ArrowUp);
        await UiTestHost.WaitForAsync(() => view.Row("#Misc").IsFocused && view.Row("Reading").IsSelected);
        Assert.Same(owner, runspace.SelectedInspectorTarget);
        Assert.Same(before, runspace.CurrentInspectorSnapshot);
        Assert.Same(deferred, runspace.ActiveInspectorEntry);
        Assert.True(read.IsEffectivelyVisible && read.IsEffectivelyEnabled);
        Assert.True(read.Focus(NavigationMethod.Tab));
        view.Press(Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => runspace.ActiveInspectorEntry is { Name: "Reading", DisplayValue: "42.5 V" });
        await view.WaitForRowsAsync("#Misc", "Reading", "Name", "Unread");
        Assert.Equal("$.Reading", runspace.SelectedPropertyPath);
        Assert.True(Assert.Single(runspace.InspectorEntries, entry => entry.Name == "Unread").CanReadLive);
        Assert.True(view.Row("Reading").Focus(NavigationMethod.Tab));
        view.Press(Key.C, PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal("42.5 V", await view.Window.Clipboard!.TryGetTextAsync());

        view.Click(view.Disclosure("Misc"));
        await view.WaitForRowsAsync("#Misc");
        Assert.Null(runspace.ActiveInspectorEntry);
        Assert.Null(runspace.SelectedPropertyPath);
        Assert.False(read.IsEffectivelyVisible);
        Assert.False(view.Inspector.FindControl<Button>("InspectorCopyValueButton")!.IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public async Task DockedCategoryKeepsTheFocusedDisclosureInTheViewportWithoutRetargeting()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var view = new CategoryWorkbench(shell);
        var window = view.Window;
        window.Width = 1040;
        window.Height = 780;
        var runspace = await view.RunAsync("""
            Add-Type -TypeDefinition @'
            using System.ComponentModel;
            public sealed class DockedCategoryFixture {
                [Category("Telemetry")] public int Rate => 42;
                [Category("Identity")] public string Station => "North";
            }
            '@
            $item = [DockedCategoryFixture]::new()
            $item | Add-Member NoteProperty Operator 'North Desk'
            $item
            """, 3);
        runspace.PreferredOutputPropertiesWidth = 220;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var dock = workspace.FindControl<Border>("OutputPropertiesPane")!;
        var dockButton = workspace.FindControl<ToggleButton>("DockPropertiesButton")!;
        view.Click(dockButton);
        await UiTestHost.WaitForAsync(() => dock.IsEffectivelyVisible && dock.Bounds.Width == 220 && dock.IsVisualAncestorOf(view.Inspector));

        view.Click(view.Layout);
        await view.WaitForMenuAsync();
        view.Click(view.Choice("Categorized"));
        await UiTestHost.WaitForAsync(() => runspace.IsInspectorCategorized);
        var details = view.Inspector.FindControl<ToggleButton>("InspectorDetailsToggle")!;
        var grip = view.Inspector.FindControl<Border>("InspectorDetailsGrip")!;
        var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(view.List, "PART_ContentPresenter");
        view.Click(details);
        await UiTestHost.WaitForAsync(() => grip.IsEffectivelyVisible && grip.Bounds.Height > 0);
        var start = view.Bounds(grip).Center;
        var end = start.WithY(start.Y - 240);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(start.WithY(start.Y - 120), RawInputModifiers.LeftMouseButton);
        await SettleAsync();
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => viewport.Bounds.Height is >= 20 and <= 30);

        var rate = Assert.Single(runspace.InspectorEntries, entry => entry.Name == "Rate");
        var target = runspace.SelectedInspectorTarget;
        var snapshot = runspace.CurrentInspectorSnapshot;
        var readSelected = view.Inspector.FindControl<Button>("InspectorReadSelectedButton")!;
        view.List.ScrollIntoView(rate);
        await UiTestHost.WaitForAsync(() => Fits(view.TryRow("Rate")));
        view.Click(view.Row("Rate"));
        AssertOwner();
        Assert.False(Fits(view.TryRow("#Misc")));

        view.Press(Key.Down, PhysicalKey.ArrowDown);
        await UiTestHost.WaitForAsync(() => view.TryRow("#Misc") is { IsFocused: true } && view.TryRow("Rate") is { IsSelected: true });
        await SettleAsync();
        AssertVisibleDisclosure();
        AssertOwner();
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-categorized-docked-focus-780.png", shell.ContentRoot)));

        view.Press(Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => view.TryRow("#Misc") is
            { IsFocused: true, DataContext: InspectorCategoryHeader { IsExpanded: false } });
        await SettleAsync();
        AssertVisibleDisclosure();
        AssertOwner();

        // Use the visible disclosure immediately; no extra scrolling or intermediate click.
        view.Click(view.Disclosure("Misc"));
        await UiTestHost.WaitForAsync(() => runspace.InspectorSheetItems.OfType<InspectorCategoryHeader>()
            .Single(header => header.Name == "Misc").IsExpanded);
        AssertOwner();

        bool Fits(Control? control) => control is { Bounds.Height: > 0 } && view.Bounds(viewport).Contains(view.Bounds(control));

        void AssertVisibleDisclosure()
        {
            var row = view.Row("#Misc");
            Assert.True(row.IsFocused);
            Assert.True(Fits(row),
                $"Focused category {view.Bounds(row)} must fit in the actual scroll viewport {view.Bounds(viewport)}.");
            Assert.True(Fits(view.Disclosure("Misc")));
        }

        void AssertOwner()
        {
            Assert.Same(target, runspace.SelectedInspectorTarget);
            Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
            Assert.Same(rate, runspace.ActiveInspectorEntry);
            Assert.Equal("$.Rate", runspace.SelectedPropertyPath);
            Assert.False(readSelected.IsEffectivelyVisible); // CLR getter is not eligible for isolated Read Selected.
        }

        static Task SettleAsync() => Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background).GetTask();
    }

    private sealed class CategoryWorkbench
    {
        private readonly MainWindowViewModel _viewModel;

        public CategoryWorkbench(UiShellHandle shell)
        {
            Window = shell.Window;
            _viewModel = shell.ViewModel;
            Window.Width = Window.MinWidth;
            Window.Height = Window.MinHeight;
            Window.SetInspectorPaneWidth(220);
            Inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(Window);
            List = Inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
            Layout = Inspector.FindControl<Button>("InspectorPropertyLayoutButton")!;
            Filter = Inspector.FindControl<TextBox>("InspectorPropertyFilter")!;
        }

        public MainWindow Window { get; }
        public InspectorToolView Inspector { get; }
        public ListBox List { get; }
        public Button Layout { get; }
        public TextBox Filter { get; }

        public async Task<RunspaceTabViewModel> RunAsync(string script, int count)
        {
            var runspace = _viewModel.SelectedRunspace!;
            runspace.CommandText = script;
            await _viewModel.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.InspectorEntries.Count == count);
            return runspace;
        }

        public Rect Bounds(Control control) => new(control.TranslatePoint(default, Window)!.Value, control.Bounds.Size);

        private ListBoxItem[] Rows() => List.GetVisualDescendants().OfType<ListBoxItem>()
            .Where(row => row.IsEffectivelyVisible && row.Bounds.Height > 0)
            .OrderBy(row => Bounds(row).Top).ToArray();

        private static string? ItemName(ListBoxItem row) => row.DataContext switch
        {
            InspectorCategoryHeader header => "#" + header.Name,
            PropertyEntryViewModel entry => entry.Name,
            _ => null
        };

        public ListBoxItem Row(string name) => Assert.Single(Rows(), row => ItemName(row) == name);
        public ListBoxItem? TryRow(string name) => Rows().SingleOrDefault(row => ItemName(row) == name);
        public Button Disclosure(string name) => Row("#" + name).GetVisualDescendants().OfType<Button>()
            .Single(button => button.Name == "InspectorCategoryDisclosure");
        public MenuItem Choice(string name) => Assert.Single(((MenuFlyout)Layout.Flyout!).Items.OfType<MenuItem>(),
            item => Equals(item.Header, name));
        public Task WaitForMenuAsync() => UiTestHost.WaitForAsync(() => Layout.Flyout!.IsOpen &&
            Choice("Categorized").IsEffectivelyVisible && Choice("Categorized").Bounds.Width > 0);

        public async Task WaitForRowsAsync(params string[] expected)
        {
            try
            {
                await UiTestHost.WaitForAsync(() => Rows().Select(ItemName).SequenceEqual(expected));
            }
            catch (TimeoutException)
            {
                Assert.Fail($"Expected {string.Join(", ", expected)}; rendered {string.Join(", ", Rows().Select(ItemName))}");
            }
        }

        public void Click(Control control, MouseButton button = MouseButton.Left)
        {
            var point = Bounds(control).Center;
            Window.MouseDown(point, button);
            Window.MouseUp(point, button);
        }

        public void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            Window.KeyPress(key, modifiers, physical, null);
            Window.KeyRelease(key, modifiers, physical, null);
        }
    }
}
