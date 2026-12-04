using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class RootCollectionInspectorUiTests
{
    [AvaloniaFact]
    public async Task RootArrayPagesInTheSheetAndKeepsCapturedIndexes()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var details = inspector.FindControl<ToggleButton>("InspectorDetailsToggle")!;
        runspace.CommandText = ",([int[]](1..58))";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.CurrentInspectorSnapshot is { IsPreview: false });
        Assert.NotEmpty(runspace.InspectorEntries);
        Assert.NotNull(runspace.FindInlineSheetRow("$[0]"));
        Assert.InRange(Indices().Length, 1, 57);
        Assert.False(details.IsChecked);
        var execution = runspace.LatestExecutionRequestId;
        while (Indices().Length < 58)
        {
            var before = Indices().Length;
            var marker = Assert.Single(runspace.InspectorSheetItems.OfType<InspectorInlineRowViewModel>(), row => row.Node.IsCollectionPage);
            await FocusAsync(list, marker);
            Press(window, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => Indices().Length > before);
        }

        Assert.Equal(Enumerable.Range(0, 58).Select(index => $"$[{index}]"), Indices());
        var final = runspace.FindInlineSheetRow("$[57]")!;
        await FocusAsync(list, final);
        list.SelectedItem = final;
        Assert.Equal("$[57]", runspace.SelectedPropertyPath);
        Assert.Equal("58", runspace.SelectedPropertyValue);
        Assert.Equal(execution, runspace.LatestExecutionRequestId);
        Assert.False(details.IsChecked);

        string[] Indices() => runspace.InspectorSheetItems.OfType<InspectorInlineRowViewModel>()
            .Where(row => row.Node.CapturedPath?.StartsWith("$[", StringComparison.Ordinal) == true)
            .Select(row => row.Node.CapturedPath!).ToArray();
    }

    [AvaloniaFact]
    public async Task RootDictionarySearchRevealsExactKeyAndDoesNotReadNestedGetters()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1010;
        window.SetInspectorPaneWidth(260);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var filter = inspector.FindControl<TextBox>("InspectorPropertyFilter")!;
        var details = inspector.FindControl<ToggleButton>("InspectorDetailsToggle")!;
        runspace.CommandText = """
            $global:RootCollectionReads = 0
            $item = [pscustomobject]@{ Address = 'dock-north'; Channel = 7 }
            $item | Add-Member ScriptProperty Deferred { $global:RootCollectionReads++; 'dock-north' }
            [ordered]@{ "North's uplink" = $item; 'South spare' = 'dock-south' }
            """;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.CurrentInspectorSnapshot is { IsPreview: false });
        var snapshot = runspace.CurrentInspectorSnapshot;
        const string key = "$['North''s uplink']";
        const string path = key + ".Address";
        Assert.NotNull(runspace.FindInlineSheetRow(key));
        var root = runspace.FindInlineSheetRow("$")!;
        await FocusAsync(list, root);
        Press(window, Key.Left, PhysicalKey.ArrowLeft);
        await UiTestHost.WaitForAsync(() => runspace.FindInlineSheetRow(key) is null);

        Assert.True(filter.Focus());
        window.KeyTextInput("dock-north");
        await UiTestHost.WaitForAsync(() => runspace.FindInlineSheetRow(path) is not null);
        Assert.Equal("1 match", runspace.InspectorFilterCount);
        Assert.False(runspace.HasNoMatchingInspectorEntries);
        Assert.DoesNotContain(runspace.InspectorSheetItems.OfType<InspectorInlineRowViewModel>(), row =>
            row.Node.IsCollectionPage || row.Node.CapturedPath == key + ".Deferred");
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        await UiTestHost.WaitForAsync(() => runspace.SelectedPropertyPath == path);
        Assert.Equal("dock-north", runspace.SelectedPropertyValue);
        Assert.False(details.IsChecked);
        var sheet = Assert.IsType<InspectorSheetShare>(InspectorSheetShare.Capture("Test", runspace.InspectorSheetItems, out _));
        Assert.Contains(sheet.Rows, row => row.Path == path && row.Value == "dock-north");
        Assert.DoesNotContain(sheet.Rows, row => row.Path == "$");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "properties-root-dictionary-compact.png", shell.ContentRoot)));
        Assert.Equal(0, Assert.IsType<PowerShellSession>(runspace.Session).NativeRunspace.SessionStateProxy.PSVariable.GetValue("RootCollectionReads"));
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
        Assert.True(filter.Focus());
        Press(window, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => runspace.FindInlineSheetRow("$") is not null && runspace.FindInlineSheetRow(key) is null);
    }

    private static async Task FocusAsync(ListBox list, object model)
    {
        list.ScrollIntoView(model);
        await UiTestHost.WaitForAsync(() => list.ContainerFromItem(model) is { IsEffectivelyVisible: true, Bounds.Height: > 0 });
        Assert.True(Assert.IsType<ListBoxItem>(list.ContainerFromItem(model)).Focus());
    }

    private static void Press(Window window, Key key, PhysicalKey physical)
    {
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        window.KeyRelease(key, RawInputModifiers.None, physical, null);
    }
}
