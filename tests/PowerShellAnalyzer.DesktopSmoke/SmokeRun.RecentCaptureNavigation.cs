using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyRecentCaptureNavigationAsync(MainWindow window, MainWindowViewModel model,
        RunspaceTabViewModel runspace, Func<string, int, Task> submit)
    {
        Stage("Apply captured number and date ranges in the native filter dialog");
        model.SelectedRunspace = runspace;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.IsHierarchicalResultsMode = false;
        await submit("""
            $start = [datetimeoffset]'2026-03-13T23:30:00Z'
            foreach ($n in 1..540) {
                [pscustomobject]@{ Latency = $n; CapturedAt = $start.AddMinutes($n) }
            }
            [pscustomobject]@{ Latency = '520'; CapturedAt = $start.AddMinutes(520) }
            """, 541);
        await WaitUntilAsync(() => model.CanFilterGroupedResults(runspace) && runspace.VisibleResultRows.Count == 541);
        var capture = runspace.CachedResultProjection;
        var filter = FindByName<Button>(window, "ResultFilterButton");
        var workspace = window.GetVisualDescendants().OfType<RunspaceWorkspaceView>().Single(view => view.IsEffectivelyVisible);
        filter.Flyout!.ShowAt(filter);
        var columns = workspace.FindControl<Button>("ResultColumnFiltersButton")!;
        await WaitUntilAsync(() => filter.Flyout.IsOpen && columns.IsEffectivelyEnabled);
        Invoke(columns);
        var dialog = await GetDialogAsync<ResultColumnFiltersWindow>(window);
        dialog.Width = dialog.MinWidth;
        dialog.Height = dialog.MinHeight;
        var draft = (ResultColumnFiltersViewModel)dialog.DataContext!;
        var mode = dialog.FindControl<ComboBox>("FacetMode")!;
        await SetRangeAsync("Latency", "Number range", "510", "530");
        Require(draft.VisibleValues.Length == 0, "The high-cardinality column should not offer a partial checklist.");
        await SetRangeAsync("CapturedAt", "Date range", "2026-03-14T08:00:00Z", "2026-03-14T08:15:00Z");
        draft.SelectedColumn = draft.Columns.Single(column => column.Label == "Latency");
        await WaitUntilAsync(() => mode.GetVisualDescendants().OfType<TextBlock>().Any(label =>
            label.IsEffectivelyVisible && label.Text == "Number range") && draft.CanApply);
        Require(draft.ActiveLabel == "2 columns filtered" && runspace.VisibleResultRows.Count == 541,
            "Staging the ranges changed the live grid.");
        await CaptureAsync(dialog, "native-result-ranges.png");
        Invoke(FindByName<Button>(dialog, "FacetApply"));
        await WaitUntilAsync(() => !dialog.IsVisible && runspace.VisibleResultRows.Count == 16);
        Require(ReferenceEquals(capture, runspace.CachedResultProjection) &&
            runspace.VisibleResultRows.Select(row => int.Parse(row["Latency"], System.Globalization.CultureInfo.InvariantCulture))
                .Order().SequenceEqual(Enumerable.Range(510, 16)), "The native range filter chose the wrong captured rows.");
        _report["ResultRanges"] = new { Captured = 541, Matching = 16, NumericTextExcluded = true };

        Stage("Find and focus a nested property without opening Details");
        await submit("""
            [pscustomobject]@{
                Name = 'Relay cabinet'
                Network = [pscustomobject]@{ Primary = [pscustomobject]@{ Address = 'relay-north' }; Backup = [pscustomobject]@{ Address = 'relay-south' } }
                Power = [pscustomobject]@{ Watts = 42 }
            }
            """, 1);
        window.SetInspectorPaneWidth(260);
        var propertyFilter = FindByName<TextBox>(window, "InspectorPropertyFilter");
        var details = FindByName<ToggleButton>(window, "InspectorDetailsToggle");
        var sheet = FindByName<ListBox>(window, "InspectorPropertySheetList");
        await WaitUntilAsync(() => runspace.CurrentInspectorSnapshot is not null && runspace.InspectorEntries.Any(entry => entry.Name == "Network"));
        if (details.IsChecked == true) details.IsChecked = false;
        Require(propertyFilter.Focus(), "The native Properties filter could not be focused.");
        Peer<IValueProvider>(propertyFilter).SetValue("relay-");
        const string primary = "$.Network.Primary.Address";
        await WaitUntilAsync(() => runspace.InspectorFilterCount == "2 matches" && runspace.FindInlineSheetRow(primary) is not null);
        Press(propertyFilter, Key.Down, PhysicalKey.ArrowDown);
        await WaitUntilAsync(() => runspace.SelectedPropertyPath == primary && sheet.IsKeyboardFocusWithin);
        Require(details.IsChecked != true && runspace.SelectedPropertyValue == "relay-north", "The filter did not select the exact inline property.");
        await CaptureAsync(window, "native-inline-property-matches.png");
        Require(propertyFilter.Focus(), "The filter could not regain focus.");
        Press(propertyFilter, Key.Escape, PhysicalKey.Escape);
        await WaitUntilAsync(() => runspace.InspectorSearchText.Length == 0 && runspace.FindInlineSheetRow(primary) is null);
        _report["InlinePropertiesFilter"] = new { Matches = 2, Path = primary, DetailsOpened = false, DisclosureRestored = true };

        Stage("Reveal and preview a Quick Open abbreviation in the native workbench");
        var root = Directory.CreateDirectory(Path.Combine(scratch, "Navigation")).FullName;
        var dev = Directory.CreateDirectory(Path.Combine(root, "scripts", "dev")).FullName;
        var release = Directory.CreateDirectory(Path.Combine(root, "scripts", "release")).FullName;
        var target = Path.Combine(release, "build.ps1");
        await File.WriteAllTextAsync(Path.Combine(dev, "build.ps1"), "# development");
        await File.WriteAllTextAsync(target, "# release");
        await model.OpenFolderAsync(root);
        var existing = model.SelectedDocument;
        var documents = model.Documents.Count;
        var reveal = await SearchAsync();
        await CaptureAsync(reveal, "native-quick-open-actions.png");
        Press(reveal.FindControl<TextBox>("QuickOpenQuery")!, Key.Enter, PhysicalKey.Enter, KeyModifiers.Alt);
        var tree = window.GetVisualDescendants().OfType<TreeView>().Single(control => control.Name == "SidebarExplorerTree");
        await WaitUntilAsync(() => !reveal.IsVisible && model.SelectedFileExplorerItem?.FullPath == target &&
            tree.GetVisualDescendants().OfType<TreeViewItem>().Any(row => row.IsFocused && ReferenceEquals(row.DataContext, model.SelectedFileExplorerItem)));
        Require(ReferenceEquals(existing, model.SelectedDocument) && model.Documents.Count == documents,
            "Reveal opened a tab or changed the draft.");
        var preview = await SearchAsync();
        Press(preview.FindControl<TextBox>("QuickOpenQuery")!, Key.Enter, PhysicalKey.Enter, KeyModifiers.Shift);
        await WaitUntilAsync(() => !preview.IsVisible && model.SelectedDocument is { IsPreview: true } selected && selected.SourcePath == target);
        _report["QuickOpen"] = new { Query = "rls bld", Revealed = "scripts/release/build.ps1", Preview = true, RevealOpenedTab = false };

        async Task SetRangeAsync(string column, string label, string low, string high)
        {
            draft.SelectedColumn = draft.Columns.Single(item => item.Label == column);
            await WaitUntilAsync(() => mode.Bounds.Width > 0 && draft.CanChangeMode && draft.Modes.Any(choice => choice.Label == label));
            mode.SelectedItem = draft.Modes.Single(choice => choice.Label == label);
            var lower = dialog.FindControl<TextBox>("FacetRangeLower")!;
            var upper = dialog.FindControl<TextBox>("FacetRangeUpper")!;
            await WaitUntilAsync(() => draft.CanEditRange && lower.IsEffectivelyVisible && lower.Bounds.Width > 0 &&
                upper.IsEffectivelyVisible && upper.Bounds.Width > 0);
            Peer<IValueProvider>(lower).SetValue(low);
            Peer<IValueProvider>(upper).SetValue(high);
        }

        async Task<WorkspaceQuickOpenWindow> SearchAsync()
        {
            window.FindControl<MenuItem>("WorkspaceQuickOpenMenuItem")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            var quickOpen = await GetDialogAsync<WorkspaceQuickOpenWindow>(window);
            var input = quickOpen.FindControl<TextBox>("QuickOpenQuery")!;
            await WaitUntilAsync(() => input.IsFocused && input.Bounds.Width > 0);
            Peer<IValueProvider>(input).SetValue("rls bld");
            var query = (WorkspaceQuickOpenViewModel)quickOpen.DataContext!;
            await WaitUntilAsync(() => query.Matches is [var match] && match.FullPath == target);
            return quickOpen;
        }
    }
}
