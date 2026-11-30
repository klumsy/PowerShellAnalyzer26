using System.Management.Automation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorLayoutUiTests
{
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
        await Dispatcher.UIThread.InvokeAsync(() => toggle.IsChecked = true);
        await UiTestHost.WaitForAsync(() => details.IsVisible && details.Bounds.Height > 0 &&
            sheet.Bounds.Height < collapsedHeight);
        Assert.True(BoundsIn(details, inspector).Top >= BoundsIn(toggle, inspector).Bottom);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "inspector-layout-220.png", shell.ContentRoot)));

        await Dispatcher.UIThread.InvokeAsync(() => toggle.IsChecked = false);
        await UiTestHost.WaitForAsync(() => !details.IsVisible &&
            Math.Abs(collapsedHeight - sheet.Bounds.Height) < 1);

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
            Assert.InRange(picker.Bounds.Height, 1, 32);
            Assert.True(picker.Bounds.Width >= inspector.Bounds.Width - 16);
            Assert.True(BoundsIn(identity, picker).Right < picker.Bounds.Width);
            Assert.True(BoundsIn(source, inspector).Right <= BoundsIn(type, inspector).Left);
            Assert.True(BoundsIn(picker, inspector).Bottom <= BoundsIn(source, inspector).Top);
            Assert.True(BoundsIn(type, inspector).Bottom <= BoundsIn(filter, inspector).Top);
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
