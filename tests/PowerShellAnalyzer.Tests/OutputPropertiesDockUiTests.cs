using System.Management.Automation;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class OutputPropertiesDockUiTests
{
    [AvaloniaFact]
    public async Task DockMovesOneInspectorAndOnlyItsOutputWidthChangesWithResizeAndF4()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1200;
        window.Height = 780;
        var first = Assert.Single(shell.ViewModel.Runspaces);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var dock = workspace.FindControl<Border>("OutputPropertiesPane")!;
        var host = workspace.FindControl<Grid>("OutputPropertiesHost")!;
        var splitter = workspace.FindControl<GridSplitter>("OutputPropertiesSplitter")!;
        var toggle = workspace.FindControl<ToggleButton>("DockPropertiesButton")!;
        var visibility = workspace.FindControl<Button>("OutputPropertiesVisibilityButton")!;
        var outputs = workspace.FindControl<TabControl>("ResultTabControl")!;
        var editor = window.FindControl<DocumentAreaView>("DocumentArea")!;
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var global = window.FindControl<Border>("InspectorPane")!;
        var debugger = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;

        first.CommandText = "[pscustomobject]@{ Name = 'North Beacon'; Zone = 'Ridge'; Status = 'Ready'; Capacity = 42; Owner = 'Field Operations' }";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !first.IsBusy && first.InspectorEntries.Any(entry => entry.DisplayValue == "North Beacon"));
        first.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        var originalEditorWidth = editor.Bounds.Width;

        Click(window, toggle);
        await UiTestHost.WaitForAsync(() => dock.IsEffectivelyVisible && dock.Bounds.Width == 240 && !global.IsEffectivelyVisible);
        Assert.Same(inspector, Assert.Single(host.Children));
        Assert.Same(inspector, Assert.Single(window.GetVisualDescendants().OfType<InspectorToolView>()));
        Assert.True(editor.Bounds.Width > originalEditorWidth);
        var rail = window.FindControl<Border>("InspectorRestoreRail")!;
        var showDebugger = Assert.Single(rail.GetVisualDescendants().OfType<Button>(), button =>
            AutomationProperties.GetName(button) == "Show debugger");
        Click(window, showDebugger);
        await UiTestHost.WaitForAsync(() => debugger.IsEffectivelyVisible && dock.IsEffectivelyVisible && editor.Bounds.Width == originalEditorWidth);
        var editorBounds = Bounds(window, editor);

        Drag(window, splitter, -64);
        await UiTestHost.WaitForAsync(() => dock.Bounds.Width == 304);
        Assert.True(splitter.Focus());
        window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
        await UiTestHost.WaitForAsync(() => dock.Bounds.Width > 304);
        var preferredWidth = dock.Bounds.Width;
        var fittedOutputWidth = outputs.Bounds.Width;
        Assert.Equal(editorBounds, Bounds(window, editor));
        Assert.True(Bounds(window, outputs).Right <= Bounds(window, splitter).X);
        Assert.InRange(Bounds(window, dock).X - Bounds(window, splitter).Right, 0, 1);
        Assert.True(Bounds(window, dock).Bottom < editorBounds.Y);

        PressF4(window);
        await UiTestHost.WaitForAsync(() => !dock.IsEffectivelyVisible && outputs.Bounds.Width > fittedOutputWidth + 300);
        Assert.False(splitter.IsEffectivelyVisible);
        Assert.True(visibility.IsFocused);
        Assert.True(debugger.IsEffectivelyVisible);
        Assert.Equal(editorBounds, Bounds(window, editor));
        Assert.False(first.IsOutputPropertiesVisibilityRequested);
        PressF4(window);
        await UiTestHost.WaitForAsync(() => dock.IsEffectivelyVisible && dock.Bounds.Width == preferredWidth);
        var resultTree = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        await UiTestHost.WaitForAsync(() => GroupRow() is not null);
        Click(window, GroupRow()!, 64);
        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        await UiTestHost.WaitForAsync(() => ObjectRow() is not null);
        Click(window, ObjectRow()!, 64);
        await UiTestHost.WaitForAsync(() => inspector.GetVisualDescendants().OfType<TextBlock>().Any(text =>
            text.IsEffectivelyVisible && text.Text == "North Beacon"));
        var copy = inspector.FindControl<Button>("InspectorCopyValueButton")!;
        await UiTestHost.WaitForAsync(() => copy.IsEffectivelyEnabled && first.SelectedInspectorEntry?.Name == "Name");
        Click(window, copy);
        Assert.Equal("North Beacon", await window.Clipboard!.TryGetTextAsync());
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "output-properties-docked.png", shell.ContentRoot)));

        await shell.ViewModel.NewRunspaceCommand.ExecuteAsync(null);
        var other = Assert.Single(shell.ViewModel.Runspaces, runspace => !ReferenceEquals(runspace, first));
        await UiTestHost.WaitForAsync(() => ReferenceEquals(shell.ViewModel.SelectedRunspace, other) && !dock.IsEffectivelyVisible && toggle.IsChecked == false);
        Assert.Contains(inspector, window.FindControl<Grid>("InspectorModeDetails")!.Children);
        Click(window, toggle);
        await UiTestHost.WaitForAsync(() => dock.IsEffectivelyVisible && dock.Bounds.Width == 240);
        PressF4(window);
        await UiTestHost.WaitForAsync(() => !dock.IsEffectivelyVisible);
        shell.ViewModel.SelectedRunspace = first;
        await UiTestHost.WaitForAsync(() => dock.IsEffectivelyVisible && dock.Bounds.Width == preferredWidth);
        Assert.Same(inspector, Assert.Single(host.Children));
        Assert.Contains(first.InspectorEntries, entry => entry.DisplayValue == "North Beacon");
        Assert.True(debugger.IsEffectivelyVisible);
        shell.ViewModel.SelectedRunspace = other;
        await UiTestHost.WaitForAsync(() => !dock.IsEffectivelyVisible);
        Assert.True(other.IsPropertiesDockedInOutput);
        Assert.False(other.IsOutputPropertiesVisibilityRequested);
        Click(window, window.FindControl<Button>("HideDockedDebuggerPaneButton")!);
        await UiTestHost.WaitForAsync(() => !global.IsEffectivelyVisible && !debugger.IsEffectivelyVisible);
        Assert.True(shell.ViewModel.IsPropertyPaneVisible);
        Click(window, toggle);
        Assert.False(other.IsPropertiesDockedInOutput);
        Assert.Contains(inspector, window.FindControl<Grid>("InspectorModeDetails")!.Children);
        await UiTestHost.WaitForAsync(() => inspector.IsEffectivelyVisible && global.IsEffectivelyVisible);

        TreeDataGridRow? GroupRow() => resultTree.GetVisualDescendants().OfType<TreeDataGridRow>()
            .FirstOrDefault(row => row.IsEffectivelyVisible && row.Bounds.Height > 0 && row.Model is ResultTreeNodeViewModel { IsGroup: true });
        TreeDataGridRow? ObjectRow() => resultTree.GetVisualDescendants().OfType<TreeDataGridRow>()
            .FirstOrDefault(row => row.IsEffectivelyVisible && row.Bounds.Height > 0 && row.Model is ResultTreeNodeViewModel { Row.OutputIndex: 0 });
    }

    [AvaloniaFact]
    public async Task TuckedDockExplainsFitAndRestoresOnlyWhenVisibilityIsRequested()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1200;
        window.Height = 780;
        window.SetSidebarPaneWidth(180);
        window.SetInspectorPaneWidth(220);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = workspace.FindControl<Grid>("OutputDockGrid")!;
        var dock = workspace.FindControl<Border>("OutputPropertiesPane")!;
        var splitter = workspace.FindControl<GridSplitter>("OutputPropertiesSplitter")!;
        var outputs = workspace.FindControl<TabControl>("ResultTabControl")!;
        var pin = workspace.FindControl<ToggleButton>("DockPropertiesButton")!;
        var button = workspace.FindControl<Button>("OutputPropertiesVisibilityButton")!;
        var label = workspace.FindControl<TextBlock>("OutputPropertiesVisibilityLabel")!;
        var icon = workspace.FindControl<PathIcon>("OutputPropertiesVisibilityIcon")!;
        var peer = ControlAutomationPeer.CreatePeerForElement(button)!;
        var editor = window.FindControl<DocumentAreaView>("DocumentArea")!;
        var debugger = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;

        await UiTestHost.WaitForAsync(() => window.ClientSize.Width == 1200 && Bounds(window, pin).Right <= 1200);
        Assert.False(button.IsEffectivelyVisible);
        Click(window, pin);
        await UiTestHost.WaitForAsync(() => dock.IsEffectivelyVisible && dock.Bounds.Width == 240);
        var rail = window.FindControl<Border>("InspectorRestoreRail")!;
        Click(window, Assert.Single(rail.GetVisualDescendants().OfType<Button>(), candidate =>
            AutomationProperties.GetName(candidate) == "Show debugger"));
        await UiTestHost.WaitForAsync(() => debugger.IsEffectivelyVisible && dock.Bounds.Width == 240);
        CheckControl("Properties shown", "Output Properties shown. Hide Properties", "Hide docked Properties (F4).");
        var shownIcon = icon.Data;
        var headerHeight = grid.Bounds.Y;

        Drag(window, splitter, -72);
        await UiTestHost.WaitForAsync(() => dock.Bounds.Width == 312);
        Assert.True(splitter.Focus());
        var fitWindowWidth = window.ClientSize.Width - grid.Bounds.Width + RunspaceWorkspaceView.MinimumOutputDockSpan;
        window.Width = fitWindowWidth;
        await UiTestHost.WaitForAsync(() => grid.Bounds.Width == RunspaceWorkspaceView.MinimumOutputDockSpan && dock.Bounds.Width == 220);
        Assert.True(dock.IsEffectivelyVisible && splitter.IsEffectivelyVisible);
        Assert.Equal(248, outputs.Bounds.Width + outputs.Margin.Left + outputs.Margin.Right);
        Assert.Equal(312, runspace.PreferredOutputPropertiesWidth);

        window.Width = fitWindowWidth - 1;
        await UiTestHost.WaitForAsync(() => grid.Bounds.Width == RunspaceWorkspaceView.MinimumOutputDockSpan - 1 && !dock.IsEffectivelyVisible);
        CheckControl("Properties tucked", "Output Properties tucked for space. Show restore guidance", "Widen the window");
        var tuckedIcon = icon.Data;
        Assert.NotSame(shownIcon, tuckedIcon);
        Assert.True(button.IsFocused);
        Assert.True(runspace.IsOutputPropertiesVisibilityRequested);
        Assert.All(grid.ColumnDefinitions.Skip(1), column => Assert.Equal(0, column.ActualWidth));
        Assert.False(splitter.IsEffectivelyVisible);
        Assert.Equal(grid.Bounds.Width, outputs.Bounds.Width + outputs.Margin.Left + outputs.Margin.Right);
        Assert.Equal(headerHeight, grid.Bounds.Y);
        var editorBounds = Bounds(window, editor);
        var debuggerBounds = Bounds(window, debugger);

        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        var guide = Assert.IsType<Flyout>(button.Flyout);
        var guideText = Assert.IsType<TextBlock>(guide.Content);
        await UiTestHost.WaitForAsync(() => guide.IsOpen && guideText.IsEffectivelyVisible);
        Assert.Contains("return automatically", guideText.Text, StringComparison.Ordinal);
        Assert.True(runspace.IsOutputPropertiesVisibilityRequested);
        Assert.False(dock.IsEffectivelyVisible);
        window.Width = fitWindowWidth;
        await UiTestHost.WaitForAsync(() => dock.IsEffectivelyVisible && !guide.IsOpen && dock.Bounds.Width == 220);
        window.Width = fitWindowWidth - 1;
        await UiTestHost.WaitForAsync(() => grid.Bounds.Width == RunspaceWorkspaceView.MinimumOutputDockSpan - 1 && !dock.IsEffectivelyVisible);

        PressF4(window);
        await UiTestHost.WaitForAsync(() => !runspace.IsOutputPropertiesVisibilityRequested);
        CheckControl("Properties hidden", "Output Properties hidden. Restore Properties", "Restore docked Properties when space allows (F4).");
        Assert.Null(button.Flyout);
        Assert.NotSame(tuckedIcon, icon.Data);
        Assert.NotSame(shownIcon, icon.Data);
        Assert.Equal(editorBounds, Bounds(window, editor));
        Assert.Equal(debuggerBounds, Bounds(window, debugger));

        window.Width = 1200;
        await UiTestHost.WaitForAsync(() => window.ClientSize.Width == 1200 && grid.Bounds.Width > RunspaceWorkspaceView.MinimumOutputDockSpan);
        Assert.False(dock.IsEffectivelyVisible);
        Click(window, button);
        await UiTestHost.WaitForAsync(() => dock.IsEffectivelyVisible && dock.Bounds.Width == 312);
        CheckControl("Properties shown", "Output Properties shown. Hide Properties", "Hide docked Properties (F4).");

        window.Width = 700;
        await UiTestHost.WaitForAsync(() => window.ClientSize.Width == 700 && !dock.IsEffectivelyVisible);
        PressF4(window);
        Assert.False(runspace.IsOutputPropertiesVisibilityRequested);
        Click(window, button);
        Assert.True(runspace.IsOutputPropertiesVisibilityRequested);
        Assert.Equal("Output Properties set to show when space allows.", shell.ViewModel.StatusText);
        Assert.False(dock.IsEffectivelyVisible);
        CheckControl("Properties tucked", "Output Properties tucked for space. Show restore guidance", "Widen the window");
        Assert.True(Bounds(window, button).Right < Bounds(window, pin).Left);
        Assert.True(Bounds(window, button).Left >= Bounds(window, workspace).Left);
        Assert.Equal(headerHeight, grid.Bounds.Y);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "output-properties-tucked.png", shell.ContentRoot)));

        window.Width = 1200;
        await UiTestHost.WaitForAsync(() => dock.IsEffectivelyVisible && dock.Bounds.Width == 312);
        CheckControl("Properties shown", "Output Properties shown. Hide Properties", "Hide docked Properties (F4).");

        void CheckControl(string expectedLabel, string expectedName, string expectedHint)
        {
            Assert.True(pin.IsChecked);
            Assert.True(runspace.IsPropertiesDockedInOutput);
            Assert.True(debugger.IsEffectivelyVisible);
            Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
            Assert.Equal(expectedLabel, label.Text);
            Assert.NotNull(icon.Data);
            Assert.Equal(expectedName, peer.GetName());
            var tip = Assert.IsType<string>(ToolTip.GetTip(button));
            Assert.Contains(expectedHint, tip, StringComparison.Ordinal);
            Assert.Equal(tip, peer.GetHelpText());
            Assert.Equal("Undock Properties from Output", ToolTip.GetTip(pin));
        }
    }

    [AvaloniaFact]
    public async Task DockPlacementAndF4CancelDraftsAndCloseTheOldTargetPicker()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var toggle = workspace.FindControl<ToggleButton>("DockPropertiesButton")!;
        var dock = workspace.FindControl<Border>("OutputPropertiesPane")!;
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var picker = inspector.FindControl<ComboBox>("InspectorTargetPicker")!;

        runspace.CommandText = "[pscustomobject]@{ Name = 'Original' }; [pscustomobject]@{ Other = 'Other' }";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.InspectorTargets.Count == 2);
        picker.SelectedIndex = 0;
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && Row() is not null);
        var capturedObject = PSObject.AsPSObject(runspace.CurrentInspectorRawValue!);
        await TypeDraftAsync("Do not write on dock");
        Click(window, toggle);
        await UiTestHost.WaitForAsync(() => dock.IsEffectivelyVisible && Row() is not null && Editor() is null);
        Assert.Equal("Original", capturedObject.Properties["Name"].Value);

        await TypeDraftAsync("Do not write on hide");
        PressF4(window);
        await UiTestHost.WaitForAsync(() => !dock.IsEffectivelyVisible);
        PressF4(window);
        await UiTestHost.WaitForAsync(() => dock.IsEffectivelyVisible && Row() is not null && Editor() is null);
        Assert.Equal("Original", capturedObject.Properties["Name"].Value);

        picker.IsDropDownOpen = true;
        await UiTestHost.WaitForAsync(() => picker.IsDropDownOpen && picker.ContainerFromIndex(1)?.IsEffectivelyVisible == true);
        await shell.ViewModel.TogglePropertyPaneCommand.ExecuteAsync(null);
        Assert.False(picker.IsDropDownOpen);
        Assert.False(dock.IsEffectivelyVisible);
        Assert.Equal("Original", capturedObject.Properties["Name"].Value);

        ListBoxItem? Row() => list.GetVisualDescendants().OfType<ListBoxItem>()
            .FirstOrDefault(item => item.DataContext is PropertyEntryViewModel { Name: "Name", SupportsInlineEditor: true });
        TextBox? Editor() => list.GetVisualDescendants().OfType<TextBox>()
            .FirstOrDefault(item => item.Classes.Contains("inspector-text-editor") && item.IsEffectivelyVisible);

        async Task TypeDraftAsync(string text)
        {
            Click(window, Row()!);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await UiTestHost.WaitForAsync(() => Editor()?.IsFocused == true);
            Editor()!.SelectAll();
            window.KeyTextInput(text);
            Assert.Equal(text, Editor()!.Text);
        }
    }

    private static void PressF4(Window window) => window.KeyPress(Key.F4, RawInputModifiers.None, PhysicalKey.F4, null);

    private static Rect Bounds(Window window, Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);

    private static void Click(Window window, Control control, double? x = null)
    {
        var bounds = Bounds(window, control);
        var point = x is null ? bounds.Center : new Point(bounds.X + Math.Min(x.Value, bounds.Width / 2), bounds.Center.Y);
        window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
    }

    private static void Drag(Window window, GridSplitter splitter, double delta)
    {
        var start = Bounds(window, splitter).Center;
        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(start + new Vector(delta / 2, 0), RawInputModifiers.LeftMouseButton);
        window.MouseMove(start + new Vector(delta, 0), RawInputModifiers.LeftMouseButton);
        window.MouseUp(start + new Vector(delta, 0), MouseButton.Left, RawInputModifiers.None);
    }
}
