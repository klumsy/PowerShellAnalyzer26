using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorCopyUiTests
{
    [AvaloniaFact]
    public async Task PointerActionsCopySelectedReadOnlyTextWithoutReadingTheGetter()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var list = UiTestHost.FindRequiredDescendant<ListBox>(window, "InspectorPropertySheetList");
        var copyName = UiTestHost.FindRequiredDescendant<Button>(window, "InspectorCopyNameButton");
        var copyValue = UiTestHost.FindRequiredDescendant<Button>(window, "InspectorCopyValueButton");
        var copyPath = UiTestHost.FindRequiredDescendant<Button>(window, "InspectorCopyPathButton");
        var readLive = UiTestHost.FindRequiredDescendant<Button>(window, "InspectorReadLiveButton");
        var clipboard = window.Clipboard!;
        window.SetInspectorPaneWidth(220);

        Assert.False(copyName.IsEffectivelyEnabled);
        Assert.False(copyValue.IsEffectivelyEnabled);
        Assert.False(copyPath.IsEffectivelyEnabled);

        var value = new GetterProbe();
        var target = new InspectorTargetViewModel("Copy fixture", value, "Output", "Fixture", "Copy fixture");
        runspace.InspectorTargets.Add(target);
        runspace.SelectedInspectorTarget = target;
        await UiTestHost.WaitForAsync(() => readLive.IsEffectivelyVisible &&
            FindRow(list, nameof(GetterProbe.Deferred)) is not null);

        var row = FindRow(list, nameof(GetterProbe.Deferred))!;
        Click(window, row);
        var entry = Assert.IsType<PropertyEntryViewModel>(list.SelectedItem);
        Assert.True(entry.IsReadOnly);
        Assert.Equal(nameof(GetterProbe.Deferred), entry.Name);
        Assert.Contains("Not read", entry.DisplayValue);
        var snapshot = runspace.CurrentInspectorSnapshot;

        Click(window, copyName);
        Assert.Equal(nameof(GetterProbe.Deferred), await clipboard.TryGetTextAsync());
        Click(window, copyValue);
        Assert.Equal(entry.DisplayValue, await clipboard.TryGetTextAsync());
        Click(window, copyPath);
        Assert.Equal("$.Deferred", await clipboard.TryGetTextAsync());
        Assert.True(row.IsFocused);
        Assert.Same(entry, list.SelectedItem);
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
        Assert.Equal(0, value.GetReadCount());

        Click(window, readLive);
        await UiTestHost.WaitForAsync(() => !readLive.IsEffectivelyVisible &&
            list.SelectedItem is PropertyEntryViewModel { DisplayValue: GetterProbe.Captured });
        var reads = value.GetReadCount();
        Assert.True(reads > 0);
        Click(window, copyValue);
        Assert.Equal(GetterProbe.Captured, await clipboard.TryGetTextAsync());
        Assert.Equal(reads, value.GetReadCount());
        var rightEdge = copyValue.TranslatePoint(new Point(copyValue.Bounds.Width, 0), window)!.Value.X;
        Assert.InRange(rightEdge, 0, window.Bounds.Width - 4);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-copy-actions.png", shell.ContentRoot)));
    }

    [AvaloniaFact]
    public async Task CapturedCopyKeepsFocusAndDraftAndDoesNotOverrideNormalTextCopy()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var list = UiTestHost.FindRequiredDescendant<ListBox>(window, "InspectorPropertySheetList");
        var filter = UiTestHost.FindRequiredDescendant<TextBox>(window, "InspectorPropertyFilter");
        var copyName = UiTestHost.FindRequiredDescendant<Button>(window, "InspectorCopyNameButton");
        var copyValue = UiTestHost.FindRequiredDescendant<Button>(window, "InspectorCopyValueButton");
        var copyPath = UiTestHost.FindRequiredDescendant<Button>(window, "InspectorCopyPathButton");
        var clipboard = window.Clipboard!;
        window.Width = 700;
        window.Height = 560;
        window.SetInspectorPaneWidth(220);
        const string name = "VeryLongDeploymentConfigurationPropertyName";
        const string captured = "Captured value\nwith a long second line that cannot fit in the Inspector column.";
        const string draft = "uncommitted draft";

        runspace.CommandText = $"[pscustomobject]@{{ {name} = '{captured}' }}";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy &&
            FindRow(list, name)?.DataContext is PropertyEntryViewModel { IsEditable: true });
        var row = FindRow(list, name)!;
        Assert.True(filter.Focus());
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        await UiTestHost.WaitForAsync(() => row.IsFocused);
        var entry = Assert.IsType<PropertyEntryViewModel>(list.SelectedItem);
        Assert.Equal(name, entry.Name);
        var label = UiTestHost.FindRequiredDescendant<TextBlock>(row, "InspectorPropertyName");
        Assert.True(Assert.Single(label.TextLayout.TextLines).HasCollapsed);

        await clipboard.SetTextAsync("sentinel");
        PressCopyName(window, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal(name, await clipboard.TryGetTextAsync());
        Assert.True(row.IsFocused);

        PressCopy(window, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal(captured, await clipboard.TryGetTextAsync());
        Assert.True(row.IsFocused);

        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => Editor()?.IsFocused == true);
        var editor = Editor()!;
        window.KeyTextInput(draft);
        editor.SelectAll();
        Assert.Equal(draft, editor.SelectedText);
        PressCopy(window, RawInputModifiers.Control);
        Assert.Equal(draft, await clipboard.TryGetTextAsync());
        PressCopyName(window, RawInputModifiers.Meta | RawInputModifiers.Shift);
        Assert.Equal(name, await clipboard.TryGetTextAsync());
        Assert.True(editor.IsFocused);
        Assert.Equal(draft, editor.SelectedText);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-copy-name-edit-220.png", shell.ContentRoot)));
        Click(window, copyName);
        Assert.Equal(name, await clipboard.TryGetTextAsync());
        Click(window, copyValue);
        Assert.Equal(captured, await clipboard.TryGetTextAsync());
        Click(window, copyPath);
        Assert.Equal("$." + name, await clipboard.TryGetTextAsync());
        await clipboard.SetTextAsync("sentinel");
        PressCopy(window, RawInputModifiers.Meta | RawInputModifiers.Shift);
        Assert.Equal(captured, await clipboard.TryGetTextAsync());
        Assert.True(editor.IsFocused);
        Assert.True(entry.IsEditing);
        Assert.Equal(draft, editor.SelectedText);
        Assert.Equal(draft, entry.EditableText);
        Assert.Equal(captured, entry.DisplayValue);

        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => row.IsFocused && !entry.IsEditing);
        Click(window, filter);
        await clipboard.SetTextAsync("sentinel");
        PressCopy(window, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal("sentinel", await clipboard.TryGetTextAsync());
        PressCopyName(window, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal("sentinel", await clipboard.TryGetTextAsync());
        Assert.True(filter.IsFocused);

        filter.Text = "no matching property";
        await UiTestHost.WaitForAsync(() => list.SelectedItem is null);
        Assert.False(copyName.IsEffectivelyEnabled);
        Assert.False(copyValue.IsEffectivelyEnabled);
        Assert.False(copyPath.IsEffectivelyEnabled);

        TextBox? Editor() => row.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(textBox =>
            textBox.Classes.Contains("inspector-text-editor") && textBox.IsEffectivelyVisible);
    }

    private static ListBoxItem? FindRow(ListBox list, string name) =>
        list.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault(row =>
            row.IsEffectivelyVisible && row.Bounds.Height > 0 && row.DataContext is PropertyEntryViewModel entry && entry.Name == name);

    private static void Click(TopLevel window, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private static void PressCopy(TopLevel window, RawInputModifiers modifiers) =>
        window.KeyPress(Key.C, modifiers, PhysicalKey.C, "c");

    private static void PressCopyName(TopLevel window, RawInputModifiers modifiers) =>
        window.KeyPress(Key.N, modifiers, PhysicalKey.N, "n");

    public sealed class GetterProbe
    {
        public const string Captured = "Captured text";
        private int _reads;

        public string Deferred
        {
            get
            {
                Interlocked.Increment(ref _reads);
                return Captured;
            }
        }

        public int GetReadCount() => Volatile.Read(ref _reads);
    }
}
