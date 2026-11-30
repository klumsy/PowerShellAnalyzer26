using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorCategoriesUiTests
{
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
            $item = [pscustomobject]@{ PSTypeName = 'PSA.CategoryRead'; Name = 'North' }
            $item | Add-Member ScriptProperty Reading { '42.5 V' }
            $item | Add-Member ScriptProperty Unread { throw 'Should stay deferred' }
            $item
            """, 3);
        var before = runspace.CurrentInspectorSnapshot;
        await view.WaitForRowsAsync("Name", "Reading", "Unread");
        view.Click(view.Layout);
        await view.WaitForMenuAsync();
        view.Click(view.Choice("Categorized"));
        await view.WaitForRowsAsync("#Misc", "Name", "Reading", "Unread");
        Assert.Same(before, runspace.CurrentInspectorSnapshot);

        view.Click(view.Row("Reading"));
        var read = view.Inspector.FindControl<Button>("InspectorReadSelectedButton")!;
        await UiTestHost.WaitForAsync(() => read.IsEffectivelyVisible && read.Bounds.Width > 0);
        Assert.True(read.Focus(NavigationMethod.Tab));
        view.Press(Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => runspace.ActiveInspectorEntry is { Name: "Reading", DisplayValue: "42.5 V" });
        await view.WaitForRowsAsync("#Misc", "Name", "Reading", "Unread");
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
