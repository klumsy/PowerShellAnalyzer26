using System.Management.Automation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorEditUiTests
{
    [AvaloniaFact]
    public async Task TextEditValidatesCommitsOnceAndPreservesExplicitFocusBehavior()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(shell.Window);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var filter = inspector.FindControl<TextBox>("InspectorPropertyFilter")!;
        var error = inspector.FindControl<TextBlock>("InspectorEditError")!;
        var picker = inspector.FindControl<ComboBox>("InspectorTargetPicker")!;
        await Dispatcher.UIThread.InvokeAsync(() => shell.Window.SetInspectorPaneWidth(220));

        runspace.CommandText = """
            Add-Type -TypeDefinition @'
            public sealed class PsaInspectorEditProbe
            {
                private int count = 5;
                public int Count { get => count; set { count = value > 20 ? 20 : value; Writes++; } }
                public int Writes { get; private set; }
                public int ReadOnly => 42;
            }
            '@
            [PsaInspectorEditProbe]::new()
            [pscustomobject]@{ Other = 'next target' }
            """;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        var readLive = inspector.FindControl<Button>("InspectorReadLiveButton")!;
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && readLive.IsEffectivelyVisible && Row("Count") is not null);
        var deferred = Assert.IsType<PropertyEntryViewModel>(Row("Count")!.DataContext);
        Assert.True(deferred.IsReadOnly);
        Assert.Contains("Not read", deferred.DisplayValue);
        await ClickAsync(shell.Window, readLive);
        await UiTestHost.WaitForAsync(() => !readLive.IsEffectivelyVisible &&
            Row("Count")?.DataContext is PropertyEntryViewModel { DisplayValue: "5", IsEditable: true });
        var value = PSObject.AsPSObject(runspace.CurrentInspectorRawValue!);

        await ClickAsync(shell.Window, Row("Count")!);
        await BeginAsync();
        await ReplaceDraftAsync("oops");
        await PressAsync(Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => error.IsEffectivelyVisible && error.Text!.StartsWith("Count:", StringComparison.Ordinal));
        Assert.Equal(5, Read("Count"));
        Assert.Equal(0, Read("Writes"));
        Assert.True(Editor()?.IsFocused);
        Assert.Equal("oops", Editor()!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "inspector-edit-validation.png", shell.ContentRoot)));

        await ReplaceDraftAsync("25");
        await PressAsync(Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => Read("Count") == 20 && Row("Count")?.IsFocused == true);
        Assert.Equal(1, Read("Writes"));
        Assert.Equal("20", runspace.SelectedInspectorEntry!.DisplayValue);
        Assert.False(error.IsEffectivelyVisible);

        await BeginAsync();
        await ReplaceDraftAsync("8");
        await PressAsync(Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => Row("Count")?.IsFocused == true);
        await ClickAsync(shell.Window, filter);
        Assert.Equal(20, Read("Count"));
        Assert.Equal(1, Read("Writes"));

        await ClickAsync(shell.Window, Row("Count")!);
        await BeginAsync();
        await ReplaceDraftAsync("7");
        await ClickAsync(shell.Window, filter);
        await UiTestHost.WaitForAsync(() => Read("Count") == 7 && filter.IsFocused && Editor() is null);
        Assert.Equal(2, Read("Writes"));

        await ClickAsync(shell.Window, Row("Count")!);
        await BeginAsync();
        await ReplaceDraftAsync("10");
        await PressAsync(Key.F4, PhysicalKey.F4);
        await UiTestHost.WaitForAsync(() => !inspector.IsEffectivelyVisible);
        await PressAsync(Key.F4, PhysicalKey.F4);
        await UiTestHost.WaitForAsync(() => Row("ReadOnly") is not null);
        Assert.Equal(7, Read("Count"));
        Assert.Equal(2, Read("Writes"));

        await ClickAsync(shell.Window, Row("ReadOnly")!);
        await PressAsync(Key.Enter, PhysicalKey.Enter);
        Assert.True(runspace.SelectedInspectorEntry!.IsReadOnly);
        Assert.Null(Editor());

        await ClickAsync(shell.Window, Row("Count")!);
        await BeginAsync();
        await ReplaceDraftAsync("11");
        await ClickAsync(shell.Window, picker);
        await UiTestHost.WaitForAsync(() => picker.IsDropDownOpen && picker.ContainerFromIndex(1)?.IsEffectivelyVisible == true);
        var next = picker.ContainerFromIndex(1)!;
        await ClickAsync(Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(next)), next);
        await UiTestHost.WaitForAsync(() => Row("Other") is not null);
        Assert.Equal(7, Read("Count"));
        Assert.Equal(2, Read("Writes"));

        int Read(string name) => Assert.IsType<int>(value.Properties[name].Value);
        ListBoxItem? Row(string name) => FindRow(list, name);
        TextBox? Editor() => list.GetVisualDescendants().OfType<TextBox>()
            .FirstOrDefault(text => text.Classes.Contains("inspector-text-editor") && text.IsEffectivelyVisible);

        async Task BeginAsync()
        {
            await PressAsync(Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => Editor()?.IsFocused == true);
        }

        Task ReplaceDraftAsync(string text) => Dispatcher.UIThread.InvokeAsync(() =>
        {
            shell.Window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
            shell.Window.KeyTextInput(text);
        }).GetTask();

        Task PressAsync(Key key, PhysicalKey physicalKey) => Dispatcher.UIThread.InvokeAsync(() =>
            shell.Window.KeyPress(key, RawInputModifiers.None, physicalKey, null)).GetTask();
    }

    [AvaloniaFact]
    public async Task EnumChoicesRemainDraftsUntilCommittedByKeyboard()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var list = UiTestHost.FindRequiredDescendant<ListBox>(shell.Window, "InspectorPropertySheetList");
        runspace.CommandText = "[pscustomobject]@{ Mode = [DayOfWeek]::Monday }";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && FindRow(list, "Mode") is not null);
        var value = PSObject.AsPSObject(runspace.CurrentInspectorRawValue!);

        await ClickAsync(shell.Window, FindRow(list, "Mode")!);
        await PressAsync(Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => Editor()?.IsFocused == true);
        Assert.Equal("Monday", Editor()!.SelectedItem);
        await PressAsync(Key.Down, PhysicalKey.ArrowDown);
        await UiTestHost.WaitForAsync(() => Editor()?.SelectedItem is string selected && selected != "Monday");
        Assert.Equal(DayOfWeek.Monday, value.Properties["Mode"].Value);
        await PressAsync(Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => FindRow(list, "Mode")?.IsFocused == true && Editor() is null);
        Assert.Equal(DayOfWeek.Monday, value.Properties["Mode"].Value);

        await PressAsync(Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => Editor()?.IsFocused == true);
        var combo = Editor()!;
        await ClickAsync(shell.Window, combo);
        await UiTestHost.WaitForAsync(() => combo.IsDropDownOpen && combo.ContainerFromIndex(2)?.IsEffectivelyVisible == true);
        var choice = combo.ContainerFromIndex(2)!;
        await ClickAsync(Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(choice)), choice);
        await UiTestHost.WaitForAsync(() => !combo.IsDropDownOpen && Equals("Tuesday", combo.SelectedItem));
        Assert.Equal(DayOfWeek.Monday, value.Properties["Mode"].Value);
        await PressAsync(Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => Editor() is null && Equals(DayOfWeek.Tuesday, value.Properties["Mode"].Value));
        Assert.Equal("Tuesday", runspace.SelectedInspectorEntry!.DisplayValue);

        ComboBox? Editor() => list.GetVisualDescendants().OfType<ComboBox>()
            .FirstOrDefault(combo => combo.Classes.Contains("inspector-enum-editor") && combo.IsEffectivelyVisible);
        Task PressAsync(Key key, PhysicalKey physicalKey) => Dispatcher.UIThread.InvokeAsync(() =>
            shell.Window.KeyPress(key, RawInputModifiers.None, physicalKey, null)).GetTask();
    }

    private static ListBoxItem? FindRow(ListBox list, string name) =>
        list.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault(row =>
            row.IsEffectivelyVisible && row.Bounds.Height > 0 && row.DataContext is PropertyEntryViewModel entry && entry.Name == name);

    private static Task ClickAsync(TopLevel window, Control control) => Dispatcher.UIThread.InvokeAsync(() =>
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 3, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }).GetTask();
}
