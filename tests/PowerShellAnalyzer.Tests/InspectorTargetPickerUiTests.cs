using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorTargetPickerUiTests
{
    [AvaloniaFact]
    public async Task TypeAheadUsesTheCapturedIdentityAndDuplicateRowsStayDistinct()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        window.SetInspectorPaneWidth(220);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var picker = inspector.FindControl<ComboBox>("InspectorTargetPicker")!;
        runspace.CommandText = """
            [pscustomobject]@{ Name = 'Harbor'; Reading = 'First harbor sample' }
            [pscustomobject]@{ Name = ('Summit station ' + ('x' * 180)); Reading = 'Summit sample' }
            [pscustomobject]@{ Name = 'Harbor'; Reading = 'Second harbor sample' }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.InspectorTargets.Count == 3 && picker.Bounds.Width > 0);
        var targets = runspace.InspectorTargets.ToArray();
        Assert.Equal(new Size(700, 560), window.ClientSize);
        picker.SelectedIndex = 0;
        await AssertInspectionAsync(targets[0], "First harbor sample");
        Assert.True(picker.Focus());
        window.KeyTextInput("suM");
        Assert.Same(targets[1], picker.SelectedItem);
        Assert.True(picker.IsFocused);
        await AssertInspectionAsync(targets[1], "Summit sample");
        var closedName = UiTestHost.FindRequiredDescendant<TextBlock>(picker, "InspectorTargetIdentity");
        Assert.StartsWith("Summit station ", closedName.Text);
        Assert.DoesNotContain("Output:", closedName.Text, StringComparison.Ordinal);
        Assert.Equal("#2", UiTestHost.FindRequiredDescendant<TextBlock>(picker, "InspectorTargetOrdinal").Text);
        Assert.Equal(targets[1].DisplayName, ToolTip.GetTip(picker));

        Press(window, Key.Space, PhysicalKey.Space);
        await UiTestHost.WaitForAsync(() => picker.IsDropDownOpen && picker.ContainerFromIndex(2) is ComboBoxItem { Bounds.Width: > 0 });
        var first = Assert.IsType<ComboBoxItem>(picker.ContainerFromIndex(0));
        var second = Assert.IsType<ComboBoxItem>(picker.ContainerFromIndex(1));
        var third = Assert.IsType<ComboBoxItem>(picker.ContainerFromIndex(2));
        Assert.Equal("Harbor", Text(first, "InspectorTargetOptionIdentity").Text);
        Assert.Equal("Harbor", Text(third, "InspectorTargetOptionIdentity").Text);
        Assert.Equal("#1", Text(first, "InspectorTargetOptionOrdinal").Text);
        Assert.Equal("#3", Text(third, "InspectorTargetOptionOrdinal").Text);
        Assert.Equal(targets[1].TypeName, Text(second, "InspectorTargetOptionType").Text);
        AssertFits(second);
        AssertFits(third);
        await UiTestHost.CaptureAsync(window, "inspector-target-picker-700.png", shell.ContentRoot);

        Press(TopLevel.GetTopLevel(third)!, Key.Down, PhysicalKey.ArrowDown);
        Press(TopLevel.GetTopLevel(third)!, Key.Enter, PhysicalKey.Enter);
        await AssertInspectionAsync(targets[2], "Second harbor sample");
        Assert.False(picker.IsDropDownOpen);
        Assert.Same(targets[2], picker.SelectedItem);

        window.Width = 1040;
        window.SetInspectorPaneWidth(360);
        await UiTestHost.WaitForAsync(() => picker.Bounds.Width >= 340);
        Assert.True(picker.Focus());
        Press(window, Key.Space, PhysicalKey.Space);
        await UiTestHost.WaitForAsync(() => picker.IsDropDownOpen && picker.ContainerFromIndex(1) is ComboBoxItem { Bounds.Width: >= 320 });
        AssertFits(Assert.IsType<ComboBoxItem>(picker.ContainerFromIndex(1)));

        void AssertFits(ComboBoxItem row)
        {
            var name = Text(row, "InspectorTargetOptionIdentity");
            var ordinal = Text(row, "InspectorTargetOptionOrdinal");
            var nameLeft = name.TranslatePoint(default, row)!.Value.X;
            var ordinalLeft = ordinal.TranslatePoint(default, row)!.Value.X;
            Assert.True(nameLeft + name.Bounds.Width <= ordinalLeft);
            Assert.True(ordinalLeft + ordinal.Bounds.Width <= row.Bounds.Width);
            Assert.InRange(row.Bounds.Width, picker.Bounds.Width - 20, picker.Bounds.Width + 2);
            var pickerCorner = window.PointToClient(picker.PointToScreen(default));
            var rowCorner = window.PointToClient(row.PointToScreen(default));
            Assert.InRange(rowCorner.X, pickerCorner.X - 2, pickerCorner.X + 8);
            Assert.InRange(row.Bounds.Height, 21, 44);
        }

        async Task AssertInspectionAsync(InspectorTargetViewModel target, string reading)
        {
            await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedInspectorTarget, target) &&
                runspace.InspectorEntries.Any(entry => entry.Name == "Reading" && entry.DisplayValue == reading));
            Assert.Same(target.RawValue, runspace.CurrentInspectorRawValue);
        }
    }

    [AvaloniaFact]
    public async Task TargetOrdinalsAreNotReusedWhenRowsRetire()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        Assert.Equal(1, runspace.NextInspectorTargetOrdinal);
        var first = AddTarget();
        var second = AddTarget();
        runspace.InspectorTargets.Remove(first);
        Assert.Equal(2, second.PickerOrdinal);
        Assert.Equal(3, AddTarget().PickerOrdinal);
        runspace.InspectorTargets.Clear();
        Assert.Equal(1, AddTarget().PickerOrdinal);

        InspectorTargetViewModel AddTarget()
        {
            var target = new InspectorTargetViewModel("Harbor", new object(), "Output", "Object", "Harbor",
                pickerOrdinal: runspace.NextInspectorTargetOrdinal);
            runspace.InspectorTargets.Add(target);
            return target;
        }
    }

    private static TextBlock Text(Control row, string name) => UiTestHost.FindRequiredDescendant<TextBlock>(row, name);

    private static void Press(TopLevel topLevel, Key key, PhysicalKey physicalKey)
    {
        topLevel.KeyPress(key, RawInputModifiers.None, physicalKey, null);
        topLevel.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
    }
}
