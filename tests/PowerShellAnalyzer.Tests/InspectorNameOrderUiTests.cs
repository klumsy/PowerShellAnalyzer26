using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorNameOrderUiTests
{
    [AvaloniaFact]
    public async Task NameHeaderCyclesInPlaceAndPreservesCapturedIdentityAndRunspaceOrder()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 850;
        window.Height = 730;
        window.SetInspectorPaneWidth(220);

        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var sort = inspector.FindControl<Button>("InspectorNameSortButton")!;
        var glyph = inspector.FindControl<PathIcon>("InspectorNameSortGlyph")!;
        var grip = inspector.FindControl<Border>("InspectorColumnDivider")!;
        var filter = inspector.FindControl<TextBox>("InspectorPropertyFilter")!;
        var first = await LoadFixtureAsync();
        string[] original = ["Zulu", "Alpha", "echo", "Bravo", "Temperature"];
        await WaitForRowsAsync(original);
        Assert.Equal("Sort properties by name", AutomationProperties.GetName(sort));
        Assert.EndsWith("Sort A to Z.", AutomationProperties.GetHelpText(sort));

        var initialGlyph = glyph.Data;
        var originalSnapshot = first.CurrentInspectorSnapshot;
        var selected = first.InspectorEntries[0];
        var deferred = first.InspectorEntries[^1];
        Click(Assert.Single(Rows(), row => ReferenceEquals(row.DataContext, selected)));
        Assert.Equal("$.Zulu", first.SelectedPropertyPath);

        // At the narrowest column split, the text, icon and resize grip have disjoint bounds.
        Assert.True(grip.Focus());
        for (var i = 0; i < 4; i++)
        {
            Press(Key.Left, PhysicalKey.ArrowLeft);
        }
        await UiTestHost.WaitForAsync(() => inspector.NameColumnWidth == 64);
        var name = sort.GetVisualDescendants().OfType<TextBlock>().Single();
        Assert.False(Assert.Single(name.TextLayout.TextLines).HasCollapsed);
        Assert.True(Bounds(name).Right <= Bounds(glyph).Left);
        Assert.True(Bounds(glyph).Right <= Bounds(sort).Right);
        Assert.True(Bounds(sort).Right <= Bounds(grip).Left + 0.5);

        Click(sort);
        Assert.Equal(InspectorNameOrder.Ascending, first.InspectorNameOrder);
        Assert.NotSame(initialGlyph, glyph.Data);
        var ascGlyph = glyph.Data;
        await WaitForRowsAsync(["Alpha", "Bravo", "echo", "Temperature", "Zulu"]);
        AssertSelection();
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-name-sort-220.png", shell.ContentRoot)));

        Assert.True(filter.Focus());
        window.KeyTextInput("Shared");
        await WaitForRowsAsync(["Alpha", "Zulu"]);
        AssertSelection();
        Assert.True(sort.Focus(NavigationMethod.Tab));
        Press(Key.Space, PhysicalKey.Space);
        Assert.Equal(InspectorNameOrder.Descending, first.InspectorNameOrder);
        Assert.NotSame(ascGlyph, glyph.Data);
        await WaitForRowsAsync(["Zulu", "Alpha"]);
        AssertSelection();
        Assert.Equal("Properties are sorted Z to A. Restore capture order.", ToolTip.GetTip(sort));

        await shell.ViewModel.NewRunspaceCommand.ExecuteAsync(null);
        var second = await LoadFixtureAsync();
        Assert.NotSame(first, second);
        Assert.Equal(InspectorNameOrder.Captured, second.InspectorNameOrder);
        await WaitForRowsAsync(original);
        shell.ViewModel.SelectedRunspace = first;
        await WaitForRowsAsync(["Zulu", "Alpha"]);
        Assert.Equal(InspectorNameOrder.Descending, first.InspectorNameOrder);
        AssertSelection();

        filter.Clear();
        Click(sort);
        Assert.Equal(InspectorNameOrder.Captured, first.InspectorNameOrder);
        await WaitForRowsAsync(original);
        AssertSelection();
        Assert.Same(initialGlyph, glyph.Data);
        Assert.Same(deferred, first.InspectorEntries[^1]);
        Assert.True(deferred.CanReadLive);

        async Task<RunspaceTabViewModel> LoadFixtureAsync()
        {
            var runspace = shell.ViewModel.SelectedRunspace!;
            runspace.CommandText = """
                Update-TypeData -TypeName PSA.Readings.NameOrder -DefaultDisplayPropertySet Zulu -Force
                $readings = [pscustomobject]@{
                    PSTypeName = 'PSA.Readings.NameOrder'
                    Zulu  = 'Shared North'
                    Alpha = 'Shared South'
                    echo  = 3
                    Bravo = 7
                }
                $readings | Add-Member ScriptProperty Temperature { throw 'Do not reevaluate me' }
                $readings
                """;
            await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.InspectorEntries.Count == 5);
            return runspace;
        }

        void AssertSelection()
        {
            Assert.Same(originalSnapshot, first.CurrentInspectorSnapshot);
            Assert.Same(selected, list.SelectedItem);
            Assert.Same(selected, Assert.Single(Rows(), row => row.IsSelected).DataContext);
            Assert.Equal("$.Zulu", first.SelectedPropertyPath);
        }

        async Task WaitForRowsAsync(string[] names)
        {
            try
            {
                await UiTestHost.WaitForAsync(() => VisibleNames().SequenceEqual(names));
            }
            catch (TimeoutException)
            {
                var current = shell.ViewModel.SelectedRunspace!;
                Assert.Fail($"Expected {string.Join(", ", names)}; rendered {string.Join(", ", VisibleNames())}. " +
                    $"Runspace {current.Name} / {current.InspectorSearchText} / {current.InspectorNameOrder}: " +
                    string.Join(", ", current.InspectorEntries.Select(entry => entry.Name)));
            }
        }

        IEnumerable<string?> VisibleNames() => Rows().Select(row =>
            row.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "InspectorPropertyName").Text);
        ListBoxItem[] Rows() => list.GetVisualDescendants().OfType<ListBoxItem>()
            .Where(row => row.IsEffectivelyVisible && row.Bounds.Height > 0 && row.DataContext is PropertyEntryViewModel)
            .OrderBy(row => Bounds(row).Top).ToArray();
        Rect Bounds(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
        void Click(Control control)
        {
            var point = Bounds(control).Center;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }
        void Press(Key key, PhysicalKey physicalKey)
        {
            window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
            window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
        }
    }
}
