using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorObjectSearchUiTests
{
    [Fact]
    public void FiltersImmutableMetadataByWordsAndExactOrdinals()
    {
        var targets = new[]
        {
            InspectorObjectChoice.Capture(new("north", new object(), "Provider", "System.IO.FileInfo", "not searched", pickerOrdinal: 2)),
            InspectorObjectChoice.Capture(new("north", new object(), "Output", "System.IO.FileInfo", "not searched", pickerOrdinal: 20)),
            InspectorObjectChoice.Capture(new("north west", new object(), "Output", "System.String", "not searched", pickerOrdinal: 21))
        };
        var token = TestContext.Current.CancellationToken;
        Assert.Same(targets[0], Assert.Single(InspectorObjectChoice.Filter(targets, "#02  fILEinfo provider", token)));
        Assert.Same(targets[1], Assert.Single(InspectorObjectChoice.Filter(targets, "  output\tFILEINFO north", token)));
        Assert.Empty(InspectorObjectChoice.Filter(targets, "not searched", token));
    }

    [AvaloniaFact]
    public async Task SearchesLargeCapturesByMetadataWithoutChangingTheInspectionUntilEnter()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, model) = (shell.Window, shell.ViewModel);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var runspace = Assert.Single(model.Runspaces);
        runspace.CommandText = """
            foreach ($i in 1..2048) {
                $side = if ($i % 2 -eq 0) { 'west' } else { 'east' }
                [pscustomobject]@{ Name = 'Relay {0} {1:0000}' -f $side, $i; Reading = $i * 10 }
            }
            """;
        await model.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.InspectorTargets.Count == 2048 &&
            runspace.CurrentInspectorSnapshot is { IsPreview: false });
        var original = runspace.SelectedInspectorTarget;
        var originalSnapshot = runspace.CurrentInspectorSnapshot;

        var search = await OpenAsync(window);
        var query = search.FindControl<TextBox>("InspectorObjectQuery")!;
        var results = search.FindControl<ListBox>("InspectorObjectMatches")!;
        await UiTestHost.WaitForAsync(() => query.IsFocused && results.ItemCount == 2048 &&
            results.ContainerFromIndex(0) is { Bounds.Height: > 0 });
        Assert.InRange(results.GetVisualDescendants().OfType<ListBoxItem>().Count(item => item.IsEffectivelyVisible), 1, 48);
        search.KeyTextInput("WEST relay output pscustomobject");
        await UiTestHost.WaitForAsync(() => results.ItemCount == 1024);
        Assert.Same(original, runspace.SelectedInspectorTarget);
        Assert.Same(originalSnapshot, runspace.CurrentInspectorSnapshot);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(search, "inspector-find-object-large.png", shell.ContentRoot)));

        query.Text = "#2039 west";
        await UiTestHost.WaitForAsync(() => results.ItemCount == 0);
        Press(search, Key.Enter, PhysicalKey.Enter);
        Assert.True(search.IsVisible);
        query.Text = "#2040";
        await UiTestHost.WaitForAsync(() => results.ItemCount == 1);
        Press(search, Key.Down, PhysicalKey.ArrowDown);
        Assert.Same(original, runspace.SelectedInspectorTarget);
        Press(search, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !search.IsVisible && runspace.SelectedInspectorTarget?.PickerOrdinal == 2040 &&
            runspace.InspectorEntries.Any(entry => entry.Name == "Reading" && entry.DisplayValue == "20400"));
        Assert.Same(runspace.InspectorTargets[2039].RawValue, runspace.CurrentInspectorRawValue);
        Assert.Equal(2048, runspace.InspectorTargets.Count);
    }

    [AvaloniaFact]
    public async Task EscapeAndResetCannotRetargetTheExistingSheet()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, model) = (shell.Window, shell.ViewModel);
        var runspace = Assert.Single(model.Runspaces);
        runspace.CommandText = "[pscustomobject]@{Name = 'Harbor'; Reading = 10}; [pscustomobject]@{Name = 'Harbor'; Reading = 20}";
        await model.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.InspectorTargets.Count == 2);
        var original = runspace.SelectedInspectorTarget;
        var search = await OpenAsync(window);
        search.FindControl<TextBox>("InspectorObjectQuery")!.Text = "#2";
        await UiTestHost.WaitForAsync(() => search.FindControl<ListBox>("InspectorObjectMatches")!.ItemCount == 1);
        Press(search, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !search.IsVisible);
        Assert.Same(original, runspace.SelectedInspectorTarget);

        search = await OpenAsync(window);
        search.FindControl<TextBox>("InspectorObjectQuery")!.Text = "#2";
        await UiTestHost.WaitForAsync(() => search.FindControl<ListBox>("InspectorObjectMatches")!.ItemCount == 1);
        runspace.InspectorTargets.Clear();
        await UiTestHost.WaitForAsync(() => !search.IsVisible);
        var replacement = new InspectorTargetViewModel("Harbor", new object(), "Output", "System.Object", "Harbor", pickerOrdinal: 2);
        runspace.InspectorTargets.Add(replacement);
        Assert.NotSame(replacement, runspace.SelectedInspectorTarget);
    }

    [AvaloniaFact]
    public async Task AppendsDoNotReorderTheReviewAndRunspaceSwitchClosesIt()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, model) = (shell.Window, shell.ViewModel);
        var first = Assert.Single(model.Runspaces);
        first.CommandText = "[pscustomobject]@{ Name = 'North dock' }; [pscustomobject]@{ Name = 'West dock' }";
        await model.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !first.IsBusy && first.InspectorTargets.Count == 2);
        var original = first.SelectedInspectorTarget;
        var search = await OpenAsync(window);
        var results = search.FindControl<ListBox>("InspectorObjectMatches")!;
        var query = search.FindControl<TextBox>("InspectorObjectQuery")!;
        query.Text = "west";
        await UiTestHost.WaitForAsync(() => results.ItemCount == 1);
        var match = results.SelectedItem;
        first.InspectorTargets.Add(new InspectorTargetViewModel("West dock", new object(), "Output", "System.Object", "West dock",
            pickerOrdinal: first.NextInspectorTargetOrdinal));
        Assert.Same(match, results.SelectedItem);
        Assert.Equal(1, results.ItemCount);
        query.Text = "#1 unmatched";
        Press(search, Key.Enter, PhysicalKey.Enter);
        Assert.True(search.IsVisible);
        Assert.Same(original, first.SelectedInspectorTarget);
        await UiTestHost.WaitForAsync(() => results.ItemCount == 0);

        await model.NewRunspaceCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !search.IsVisible && !ReferenceEquals(first, model.SelectedRunspace));
        Assert.Same(original, first.SelectedInspectorTarget);
        Assert.Null(model.SelectedRunspace!.SelectedInspectorTarget);
    }

    [AvaloniaFact]
    public async Task ThePropertiesHeaderMenuOpensTheSamePicker()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, model) = (shell.Window, shell.ViewModel);
        var runspace = Assert.Single(model.Runspaces);
        runspace.CommandText = "[pscustomobject]@{ Name = 'Menu fixture' }";
        await model.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.CurrentInspectorSnapshot is { IsPreview: false });
        var header = UiTestHost.FindRequiredDescendant<Button>(window, "InspectorPropertyLayoutButton");
        var flyout = Assert.IsType<MenuFlyout>(header.Flyout);
        flyout.ShowAt(header);
        var find = Assert.Single(flyout.Items.OfType<MenuItem>(), item => item.Name == "FindInspectorObjectMenuItem");
        await UiTestHost.WaitForAsync(() => flyout.IsOpen && find.IsEffectivelyEnabled);
        find.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var dialog = await WaitForPickerAsync(window);
        Assert.Equal(1, dialog.FindControl<ListBox>("InspectorObjectMatches")!.ItemCount);
        Press(dialog, Key.Escape, PhysicalKey.Escape);
    }

    private static async Task<Window> OpenAsync(MainWindow window)
    {
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var picker = inspector.FindControl<ComboBox>("InspectorTargetPicker")!;
        Assert.True(picker.Focus());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        return await WaitForPickerAsync(window);
    }

    private static async Task<Window> WaitForPickerAsync(MainWindow window)
    {
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.Any(dialog => dialog is { Title: "Find Object", IsVisible: true }));
        return Assert.Single(window.OwnedWindows, dialog => dialog is { Title: "Find Object", IsVisible: true });
    }

    private static void Press(TopLevel surface, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        surface.KeyPress(key, modifiers, physical, null);
        if (surface.IsVisible) surface.KeyRelease(key, modifiers, physical, null);
    }
}
