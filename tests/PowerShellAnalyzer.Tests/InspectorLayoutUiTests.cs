using System.Management.Automation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorLayoutUiTests
{
    [AvaloniaFact]
    public async Task FilterKeepsTheObjectPickersBoundsWhileTypingClearingAndResizing()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 840;
        shell.Window.SetInspectorPaneWidth(220);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(shell.Window);
        var picker = inspector.FindControl<ComboBox>("InspectorTargetPicker")!;
        var filter = inspector.FindControl<TextBox>("InspectorPropertyFilter")!;
        var clear = inspector.FindControl<Button>("InspectorClearPropertyFilter")!;
        await UiTestHost.WaitForAsync(() => picker.Bounds.Width > 0 && filter.Bounds.Width > 0);
        var idleHeight = filter.Bounds.Height;
        AssertAligned();
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "inspector-filter-aligned-220.png", shell.ContentRoot)));
        Assert.True(filter.Focus());
        shell.Window.KeyTextInput("Voltage");
        await UiTestHost.WaitForAsync(() => clear.IsEffectivelyVisible && clear.Bounds.Width > 0);
        AssertAligned();
        Assert.Equal(idleHeight, filter.Bounds.Height);
        Assert.True(BoundsIn(filter, inspector).Contains(BoundsIn(clear, inspector)));
        shell.Window.Width = 1120;
        shell.Window.SetInspectorPaneWidth(360);
        await UiTestHost.WaitForAsync(() => picker.Bounds.Width > 300 && filter.Bounds.Width > 300);
        AssertAligned();
        Assert.True(BoundsIn(filter, inspector).Contains(BoundsIn(clear, inspector)));
        Assert.True(clear.Focus());
        shell.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        shell.Window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => !clear.IsEffectivelyVisible && filter.IsFocused);
        AssertAligned();

        void AssertAligned()
        {
            var first = BoundsIn(picker, inspector);
            var second = BoundsIn(filter, inspector);
            Assert.InRange(Math.Abs(first.Left - second.Left), 0, 0.5);
            Assert.InRange(Math.Abs(first.Right - second.Right), 0, 0.5);
        }
    }

    [AvaloniaFact]
    public async Task LongInspectorLabelsFitWhenThePaneResizesAndDetailsReclaimSpace()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(shell.Window);
        var pane = UiTestHost.FindRequiredDescendant<Border>(shell.Window, "InspectorPane");
        var picker = UiTestHost.FindRequiredDescendant<ComboBox>(inspector, "InspectorTargetPicker");
        var source = UiTestHost.FindRequiredDescendant<TextBlock>(inspector, "InspectorSourceLabel");
        var type = UiTestHost.FindRequiredDescendant<TextBlock>(inspector, "InspectorTypeName");
        var filter = UiTestHost.FindRequiredDescendant<TextBox>(inspector, "InspectorPropertyFilter");
        var sheet = UiTestHost.FindRequiredDescendant<Border>(inspector, "InspectorPropertyGridHost");
        var toggle = UiTestHost.FindRequiredDescendant<ToggleButton>(inspector, "InspectorDetailsToggle");
        var details = UiTestHost.FindRequiredDescendant<Border>(inspector, "InspectorDetailsPanel");
        var tabs = inspector.FindControl<TabControl>("InspectorDetailsTabs")!;
        var tree = inspector.FindControl<TreeView>("InspectorDetailsTree")!;
        var property = new PropertyEntryViewModel("Property" + new string('N', 240), new string('V', 480));
        var fixture = new PSObject();
        fixture.Properties.Add(new PSNoteProperty(property.Name, property.DisplayValue));
        var target = new InspectorTargetViewModel(
            "(1) Output: " + new string('A', 240),
            fixture,
            "Output",
            "Example.VeryLongPowerShellType." + new string('T', 240),
            "Selected from the live output");

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            runspace.InspectorTargets.Add(target);
            runspace.SelectedInspectorTarget = target;
        });
        await UiTestHost.WaitForAsync(() =>
            picker.SelectedItem == target && picker.Bounds.Width > 0 &&
            sheet.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == property.DisplayValue));

        AssertLayout();
        var initialColumnWidth = inspector.NameColumnWidth;

        await ResizeAsync(420);
        AssertLayout();
        Assert.True(inspector.NameColumnWidth > initialColumnWidth);

        await ResizeAsync(220);
        AssertLayout();
        Assert.True(inspector.NameColumnWidth <= initialColumnWidth);

        var collapsedHeight = sheet.Bounds.Height;
        Assert.False(details.IsVisible);
        await ClickAsync(toggle);
        await UiTestHost.WaitForAsync(() => details.IsVisible && tree.Bounds.Height > 0 &&
            sheet.Bounds.Height < collapsedHeight);
        var root = Assert.Single(tree.GetVisualDescendants().OfType<TreeViewItem>());
        var compactHeight = details.Bounds.Height;
        Assert.InRange(compactHeight, 30, 70);
        Assert.InRange(BoundsIn(details, inspector).Bottom - BoundsIn(root, inspector).Bottom, 0, 10);
        Assert.InRange(collapsedHeight - sheet.Bounds.Height - compactHeight, 7, 9);
        Assert.True(BoundsIn(details, inspector).Top >= BoundsIn(toggle, inspector).Bottom);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "inspector-details-fit-220.png", shell.ContentRoot)));

        await ClickAsync(Tab("Captured"));
        var captured = inspector.FindControl<TextBox>("InspectorCapturedValue")!;
        await UiTestHost.WaitForAsync(() => captured.IsEffectivelyVisible && details.Bounds.Height > compactHeight);
        Assert.True(captured.IsReadOnly);
        Assert.Equal(property.DisplayValue, captured.Text);
        Assert.InRange(details.Bounds.Height, 80, 150);
        var capturedScroll = captured.FindAncestorOfType<ScrollViewer>()!;
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "inspector-details-captured-220.png", shell.ContentRoot)));
        Assert.True(capturedScroll.Extent.Height > capturedScroll.Viewport.Height,
            $"Captured scroll extent {capturedScroll.Extent}, viewport {capturedScroll.Viewport}, value bounds {captured.Bounds}, details {details.Bounds}.");
        shell.Window.MouseWheel(BoundsIn(capturedScroll, shell.Window).Center, new Vector(0, -1));
        await UiTestHost.WaitForAsync(() => capturedScroll.Offset.Y > 0);

        await ClickAsync(Tab("Raw"));
        var raw = inspector.FindControl<TextBox>("InspectorRawValue")!;
        await UiTestHost.WaitForAsync(() => raw.IsEffectivelyVisible && raw.Bounds.Height > 22);
        Assert.True(raw.IsReadOnly);
        Assert.Equal(runspace.InspectorRawText, raw.Text);
        var rawScroll = UiTestHost.FindRequiredDescendant<ScrollViewer>(raw);
        Assert.True(rawScroll.Extent.Height > rawScroll.Viewport.Height);
        Assert.InRange(details.Bounds.Height, 62, 150);

        await ClickAsync(Tab("Tree"));
        await UiTestHost.WaitForAsync(() => tree.IsEffectivelyVisible && Math.Abs(compactHeight - details.Bounds.Height) <= 1);
        root = Assert.Single(tree.GetVisualDescendants().OfType<TreeViewItem>());
        await ClickAsync(root);
        shell.Window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        await UiTestHost.WaitForAsync(() => root.IsExpanded && details.Bounds.Height > compactHeight);

        await ClickAsync(toggle);
        await UiTestHost.WaitForAsync(() => !details.IsVisible &&
            Math.Abs(collapsedHeight - sheet.Bounds.Height) < 1);

        TabItem Tab(string header) => Assert.Single(tabs.Items.OfType<TabItem>(), tab => Equals(tab.Header, header));

        Task ClickAsync(Control control) => Dispatcher.UIThread.InvokeAsync(() =>
        {
            var point = BoundsIn(control, shell.Window).Center;
            shell.Window.MouseDown(point, MouseButton.Left);
            shell.Window.MouseUp(point, MouseButton.Left);
        }).GetTask();

        async Task ResizeAsync(double width)
        {
            await Dispatcher.UIThread.InvokeAsync(() => shell.Window.SetInspectorPaneWidth(width));
            await UiTestHost.WaitForAsync(() => Math.Abs(pane.Bounds.Width - width) < 1);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        }

        void AssertLayout()
        {
            var identity = UiTestHost.FindRequiredDescendant<TextBlock>(picker, "InspectorTargetIdentity");
            var propertyName = Assert.Single(sheet.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text == property.Name);
            var propertyValue = Assert.Single(sheet.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text == property.DisplayValue);
            var valueHeading = Assert.Single(sheet.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text == "Value");

            Assert.Same(target, picker.SelectedItem);
            Assert.Equal(target.DisplayName, identity.Text);
            Assert.Equal(target.SourceKind, source.Text);
            Assert.Equal(target.TypeName, type.Text);
            Assert.Equal(target.DisplayName, ToolTip.GetTip(picker));
            Assert.Equal(target.DetailText, ToolTip.GetTip(source));
            Assert.Equal(target.TypeName, ToolTip.GetTip(type));
            Assert.Equal(property.Name, ToolTip.GetTip(propertyName));
            Assert.Equal(property.DisplayValue, ToolTip.GetTip(propertyValue));
            Assert.InRange(picker.Bounds.Height, 1, 32);
            Assert.True(picker.Bounds.Width >= inspector.Bounds.Width - 16);
            Assert.True(BoundsIn(identity, picker).Right < picker.Bounds.Width);
            Assert.True(BoundsIn(source, inspector).Right <= BoundsIn(type, inspector).Left);
            Assert.True(BoundsIn(picker, inspector).Bottom <= BoundsIn(source, inspector).Top);
            Assert.True(BoundsIn(type, inspector).Bottom <= BoundsIn(filter, inspector).Top);
            Assert.InRange(Math.Abs(BoundsIn(filter, inspector).Left - BoundsIn(picker, inspector).Left), 0, 0.5);
            Assert.InRange(Math.Abs(BoundsIn(filter, inspector).Right - BoundsIn(picker, inspector).Right), 0, 0.5);
            Assert.True(BoundsIn(filter, inspector).Bottom <= BoundsIn(sheet, inspector).Top);
            Assert.True(BoundsIn(propertyName, sheet).Right <= BoundsIn(propertyValue, sheet).Left);
            Assert.InRange(Math.Abs(BoundsIn(valueHeading, sheet).Left - BoundsIn(propertyValue, sheet).Left), 0, 1);
            Assert.InRange(BoundsIn(propertyValue, sheet).Right, sheet.Bounds.Width - 24, sheet.Bounds.Width);
        }
    }

    private static Rect BoundsIn(Control control, Visual ancestor)
    {
        return new Rect(control.TranslatePoint(default, ancestor)!.Value, control.Bounds.Size);
    }
}
