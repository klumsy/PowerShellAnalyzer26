using System.Collections;
using System.Management.Automation;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyWorkbenchParityAsync(MainWindow window, MainWindowViewModel model, RunspaceTabViewModel runspace)
    {
        Stage("Complete and navigate a versioned nested module through Join-Path before import");
        var parts = Directory.CreateDirectory(Path.Combine(scratch, "Parts")).FullName;
        var childPath = Path.Combine(parts, "Ridge.psm1");
        const string command = "Get-PsaNativeRidgeReading";
        const string childSource = """
            function Get-PsaNativeRidgeReading {
                [CmdletBinding()]
                param([ValidateSet('North Lab', 'South Ridge')][string]$Station)
                $Station
            }
            """;
        await File.WriteAllTextAsync(childPath, childSource);
        await File.WriteAllTextAsync(Path.ChangeExtension(childPath, ".psd1"),
            "@{ RootModule = 'Ridge.psm1'; ModuleVersion = '2.1'; FunctionsToExport = 'Get-PsaNativeRidgeReading' }");
        await File.WriteAllTextAsync(Path.Combine(scratch, "Network.psd1"), """
            @{
                ModuleVersion = '1.0'
                NestedModules = @(@{ ModuleName = './Parts/Ridge.psd1'; RequiredVersion = '2.1' })
                FunctionsToExport = @('Get-PsaNativeRidgeReading')
            }
            """);
        const string prefix = "Import-Module -Name (Join-Path $PSScriptRoot 'Network.psd1')\nNetwork\\Get-PsaNativeRidgeReading -Station ";
        const string suffix = " # keep this note";
        var callerPath = Path.Combine(scratch, "Relay.ps1");
        await File.WriteAllTextAsync(callerPath, prefix + "NoTypo" + suffix);
        model.AutoParse = false;
        await model.OpenFolderAsync(scratch);
        await model.OpenDocumentFromPathAsync(callerPath);
        var caller = model.SelectedDocument!;
        var editorView = window.GetVisualDescendants().OfType<DocumentEditorView>().Single(view => view.IsEffectivelyVisible);
        var editor = FindByName<TextEditor>(editorView, "Editor");
        editorView.FocusEditor();
        editor.CaretOffset = prefix.Length + 2;
        Press(editor.TextArea, Key.Space, PhysicalKey.Space, KeyModifiers.Control);
        await WaitUntilAsync(() => editorView.IsCompletionWindowOpen && editorView.VisibleCompletionItems.SequenceEqual(["'North Lab'"]),
            () => "The editor did not offer the nested manifest's ValidateSet value.");
        Press(editor.TextArea, Key.Tab, PhysicalKey.Tab);
        await WaitUntilAsync(() => caller.Text == prefix + "'North Lab'" + suffix);
        editor.CaretOffset = prefix.Length + 3;
        Press(editor.TextArea, Key.Space, PhysicalKey.Space, KeyModifiers.Control | KeyModifiers.Shift);
        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<CommandSignatureCard>().Any(card =>
            card.FindControl<TextBlock>("SignatureOrigin")?.Text == "Module file | Network | Parts/Ridge.psm1" &&
            card.FindControl<TextBlock>("SignatureActiveParameter")?.Text == "-Station"),
            () => "Signature help did not identify the nested module source and active parameter.");
        await CaptureAsync(window, "native-nested-module-signature.png");
        editor.CaretOffset = caller.Text.IndexOf(command, StringComparison.Ordinal) + 3;
        Press(editor.TextArea, Key.F12, PhysicalKey.F12, KeyModifiers.Alt);
        await WaitUntilAsync(() => model.SelectedDocument?.SourcePath == childPath &&
            FindByName<TextEditor>(window, "Editor").CaretOffset == childSource.IndexOf(command, StringComparison.Ordinal),
            () => "Go to Definition did not open the exact nested source location.");
        Require(!runspace.TranscriptBlocks.Any(block => block.HasCommandText || block.Entries.Count > 0),
            "Source IntelliSense executed a command in the interactive runspace.");
        _report["NestedModule"] = new { Import = "Join-Path", Completion = "'North Lab'", Parameter = "-Station", Source = "Parts/Ridge.psm1" };

        Stage("Rank filtered PowerShell objects in the native Results Explorer");
        await SubmitAsync("""
            [pscustomobject]@{ Zone='Coastal'; Station='Alder Bay'; Watts=22; State='Live' }
            [pscustomobject]@{ Zone='Coastal'; Station='Bower Point'; Watts=80; State='Retired' }
            [pscustomobject]@{ Zone='Harbor'; Station='Shipyard'; Watts=41; State='Live' }
            [pscustomobject]@{ Zone='Harbor'; Station='North Pier'; Watts=30; State='Live' }
            """, 4);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        await WaitUntilAsync(() => runspace.VisibleResultRows.Count == 4 && runspace.GroupedResultsTreeSource is not null,
            () => "Results Explorer did not publish the table projection.");
        runspace.SetResultGroupingKeys(["Zone"]);
        await WaitUntilAsync(() => runspace.GroupedResultsTreeSource?.Items.FirstOrDefault()?.GroupKey == "Coastal",
            () => "Results Explorer did not publish the initial Zone groups.");
        var grouped = runspace.GroupedResultsTreeSource!;
        grouped.Expand(new IndexPath(0));
        grouped.RowSelection!.SelectedIndex = new IndexPath(0, 0);
        await WaitUntilAsync(() => runspace.SelectedResultRow?["Station"] == "Alder Bay" && runspace.CurrentInspectorRawValue is not null);
        var inspected = runspace.CurrentInspectorRawValue;
        var grouping = FindByName<Button>(window, "ResultGroupKeysButton");
        grouping.Flyout!.ShowAt(grouping);
        var workbench = window.GetVisualDescendants().OfType<RunspaceWorkspaceView>().Single(view => view.IsEffectivelyVisible);
        var orderButton = workbench.FindControl<Button>("ResultGroupOrderButton")!;
        await WaitUntilAsync(() => grouping.Flyout.IsOpen && orderButton.IsEffectivelyEnabled);
        Invoke(orderButton);
        var order = await GetDialogAsync<ResultGroupOrderWindow>(window);
        order.FindControl<ComboBox>("GroupOrderMode")!.SelectedIndex = 2;
        Require(order.FindControl<ComboBox>("GroupOrderMeasure")!.SelectedItem is ResultSummaryColumn { Key: "Watts" },
            "The rank dialog did not select the only numeric measure.");
        Invoke(order.FindControl<Button>("ApplyGroupOrder")!);
        await WaitUntilAsync(() => !order.IsVisible &&
            runspace.GroupedResultsTreeSource!.Items.First() is { GroupKey: "Coastal", GroupMeasureText: "102" });
        var filter = FindByName<Button>(window, "ResultFilterButton");
        filter.Flyout!.ShowAt(filter);
        var filterInput = workbench.FindControl<TextBox>("ResultFilterInput")!;
        await WaitUntilAsync(() => filter.Flyout.IsOpen && filterInput.IsEffectivelyVisible);
        Peer<IValueProvider>(filterInput).SetValue("Live");
        var applyFilter = workbench.FindControl<Button>("ResultFilterApply")!;
        await WaitUntilAsync(() => applyFilter.IsEffectivelyEnabled);
        Invoke(applyFilter);
        await WaitUntilAsync(() => !filter.Flyout.IsOpen && runspace.GroupedFilter?.Query == "Live");
        var ranked = runspace.GroupedResultsTreeSource!;
        Require(ranked.Items.First() is { GroupKey: "Harbor", GroupMeasureText: "71" } &&
            ranked.RowSelection!.SelectedItem?.Row?["Station"] == "Alder Bay" &&
            ReferenceEquals(inspected, runspace.CurrentInspectorRawValue),
            "Changing the filtered ranking did not preserve selection and inspection.");
        await CaptureAsync(window, "native-filtered-group-ranking.png");
        _report["GroupRanking"] = new { Before = "Coastal: 102", After = "Harbor: 71", Selection = "Alder Bay" };

        Stage("Edit a nested property collection without replaying the pipeline");
        runspace.IsHierarchicalResultsMode = true;
        await SubmitAsync("""
            $map = [ordered]@{ 'North pier'=12; 'South pier'=24 }
            $plan = [pscustomobject]@{ Duty='Night relay'; Rates=$map }
            [pscustomobject]@{ Station='Harbor station'; Plan=$plan }
            $plan
            [pscustomobject]@{ Duty='Separate reference'; Rates=$map }
            """, 3);
        var owner = (PSObject)runspace.ResultRows[0]!;
        var plan = (PSObject)owner.Properties["Plan"].Value;
        var sibling = (PSObject)runspace.ResultRows[1]!;
        var unrelated = (PSObject)runspace.ResultRows[2]!;
        var original = sibling.Properties["Rates"].Value;
        runspace.SelectedInspectorTarget = runspace.FindInspectorTarget(owner);
        window.SetInspectorPaneWidth(280);
        var sheet = FindByName<ListBox>(window, "InspectorPropertySheetList");
        await WaitUntilAsync(() => runspace.InspectionRequest is null &&
            runspace.InspectorEntries.Any(entry => entry is { Name: "Plan", CanExpandInline: true }));
        var property = runspace.InspectorEntries.Single(entry => entry.Name == "Plan");
        await WaitUntilAsync(() => sheet.ContainerFromItem(property) is { Bounds.Height: > 0 });
        Invoke(FindByName<Button>(sheet.ContainerFromItem(property)!, "InspectorRootDisclosure"));
        const string path = "$.Plan.Rates";
        Control? Row() => runspace.FindInlineSheetRow(path) is { } row ? sheet.ContainerFromItem(row) : null;
        await WaitUntilAsync(() => Row() is { Bounds.Height: > 0 } && runspace.FindInlineSheetRow(path) is { Node.CanEditNestedCollection: true });
        Invoke(FindByName<Button>(Row()!, "InspectorEditNestedItems"));
        var collection = await GetDialogAsync<InspectorCollectionEditorWindow>(window);
        var value = FindByName<TextBox>(collection, "CollectionValue");
        await WaitUntilAsync(() => value.IsEffectivelyEnabled && value.Text == "12");
        Peer<IValueProvider>(value).SetValue("46");
        var applyCollection = FindByName<Button>(collection, "CollectionApply");
        await WaitUntilAsync(() => applyCollection.IsEffectivelyEnabled);
        await CaptureAsync(collection, "native-nested-collection-editor.png");
        var execution = runspace.LatestExecutionRequestId;
        Invoke(applyCollection);
        await WaitUntilAsync(() => !collection.IsVisible && sibling.Properties["Rates"].Value is IDictionary rates &&
            rates["North pier"] is 46 && ReferenceEquals(rates, plan.Properties["Rates"].Value));
        Require(ReferenceEquals(original, unrelated.Properties["Rates"].Value) && ((IDictionary)original)["North pier"] is 12 &&
            runspace.LatestExecutionRequestId == execution,
            "The edit mutated an unrelated reference or started a new pipeline.");
        _report["NestedCollection"] = new { Path = path, Before = 12, After = 46, SeparateReference = 12 };

        await VerifyRecentWorkbenchAsync(window, model, runspace, SubmitAsync);
        await VerifyRecentCaptureNavigationAsync(window, model, runspace, SubmitAsync);
        await VerifyLargeResultsPagingAsync(window, model, runspace, SubmitAsync);
        await VerifyComparedFieldValuesAsync(window, runspace, SubmitAsync);
        await VerifyShortHierarchyResultsAsync(window, runspace, SubmitAsync);

        async Task SubmitAsync(string script, int expectedRows)
        {
            var owner = model.SelectedRunspace!;
            var input = FindById<TextBox>(window, "PsaConsoleInput");
            Peer<IValueProvider>(input).SetValue(script);
            var before = owner.ExecutionRevision;
            Invoke(FindById<Button>(window, "PsaConsoleRun"));
            // A queued request can already have an ID while the old results are still displayed.
            await WaitUntilAsync(() => !owner.IsBusy && owner.ExecutionRevision > before &&
                owner.ResultRows.Count == expectedRows, () => $"Expected {expectedRows} live results, got {owner.ResultRows.Count}.");
        }
    }

    private static void Invoke(Button button) => Peer<IInvokeProvider>(button).Invoke();

    private static async Task<T> GetDialogAsync<T>(Window owner) where T : Window
    {
        await WaitUntilAsync(() => owner.OwnedWindows.OfType<T>().Any(dialog =>
            dialog.IsVisible && dialog.TryGetPlatformHandle() is { Handle: var handle } && handle != IntPtr.Zero),
            () => $"The native {typeof(T).Name} did not open.");
        return owner.OwnedWindows.OfType<T>().Single(dialog => dialog.IsVisible);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
