using System.Management.Automation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorRowActionsUiTests
{
    private const string Report = "North relay\n  Status: ready\n  Retry policy: 3 attempts\n  Service: uplink";
    private const string StoreValueAction = "Store Value in Variable...";

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ParentDrillRestoresVisitedPagesWithoutSelectingAReplacedItem(bool replace)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1030;
        window.Height = 750;
        window.SetInspectorPaneWidth(244);
        var owner = shell.ViewModel;
        var runspace = Assert.Single(owner.Runspaces);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var sheet = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var back = inspector.FindControl<Button>("InspectorReturnToParent")!;
        const string key = "node-43";
        const string path = "$['node-43']";
        runspace.CommandText = """
            $global:PageDrillGetterReads = 0
            $members = [ordered]@{}
            1..82 | ForEach-Object {
                $members[('node-{0:d2}' -f $_)] = [pscustomobject]@{ Relay = "Station $_"; Signal = -$_ }
            }
            $members['node-43'] | Add-Member ScriptProperty Deferred { $global:PageDrillGetterReads++; 'must not read' }
            $members
            """;
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.CurrentInspectorSnapshot is { IsPreview: false } &&
            runspace.InspectionRequest is null && runspace.PropertyTree is [var root] && root.Children.Any(node => node.IsCollectionPage));
        var parent = runspace.SelectedInspectorTarget!;
        var request = runspace.LatestExecutionRequestId;
        var inputs = runspace.TranscriptBlocks.ToArray();
        runspace.CommandText = "$unfinished |";
        Assert.Equal(20, ItemCount());
        Assert.Null(runspace.FindInspectorTreeNode(path));
        for (var step = 0; step < 2; step++)
        {
            var page = Assert.Single(Assert.Single(runspace.PropertyTree).Children, node => node.IsCollectionPage);
            Assert.True(await owner.LoadInspectorCollectionPageAsync(runspace, page));
        }
        Assert.Equal(60, ItemCount());
        Assert.NotNull(runspace.FindInspectorTreeNode(path));
        Assert.Null(runspace.FindInspectorTreeNode("$['node-61']"));
        runspace.InspectorSearchText = key;
        var member = await FindInlineRowAsync(sheet, key);
        Click(member, MouseButton.Right);
        var drill = await MenuOptionAsync(member, "Inspect as Object");
        Assert.DoesNotContain(member.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, StoreValueAction));
        Click(drill);
        await UiTestHost.WaitForAsync(() => back.IsEffectivelyVisible && runspace.InspectionRequest is null &&
            runspace.InspectorEntries.Any(entry => entry.Name == "Relay" && entry.DisplayValue == "Station 43"));

        if (replace)
        {
            var dictionary = Assert.IsType<System.Collections.Specialized.OrderedDictionary>(PSObject.AsPSObject(parent.RawValue).BaseObject);
            dictionary[key] = PSObject.AsPSObject(new { Relay = "Replacement" });
        }

        Click(back);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedInspectorTarget, parent) &&
            runspace.CurrentInspectorSnapshot is { IsPreview: false } && runspace.InspectionRequest is null);
        Assert.Equal(key, runspace.InspectorSearchText);
        Assert.Equal(60, ItemCount());
        if (replace)
        {
            var filter = inspector.FindControl<TextBox>("InspectorPropertyFilter")!;
            await UiTestHost.WaitForAsync(() => filter.IsFocused && owner.StatusText.Contains("no longer at that path", StringComparison.Ordinal));
            Assert.NotEqual(path, runspace.SelectedPropertyPath);
            Assert.NotNull(runspace.FindInspectorTreeNode(path));
        }
        else
        {
            await UiTestHost.WaitForAsync(() => runspace.SelectedPropertyPath == path);
            var returned = await FindInlineRowAsync(sheet, key);
            Click(returned, MouseButton.Right);
            Click(await MenuOptionAsync(returned, "Copy Path"));
            Assert.Equal(path, await window.Clipboard!.TryGetTextAsync());
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-return-to-paged-member.png", shell.ContentRoot)));
        }
        Assert.Equal(request, runspace.LatestExecutionRequestId);
        Assert.Equal(inputs, runspace.TranscriptBlocks.ToArray());
        Assert.Equal("$unfinished |", runspace.CommandText);
        Assert.Equal(0, Assert.IsType<PowerShellSession>(runspace.Session).NativeRunspace.SessionStateProxy.PSVariable.GetValue("PageDrillGetterReads"));

        int ItemCount() => Assert.Single(runspace.CurrentInspectorSnapshot!.Tree).Children.Count(node => node.CapturedPath is not null);
    }

    [AvaloniaFact]
    public async Task InspectsTheExactRootCollectionMemberAndReturnsThroughTheDrillTrail()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1050;
        window.Height = 760;
        window.SetInspectorPaneWidth(265);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var back = inspector.FindControl<Button>("InspectorReturnToParent")!;
        runspace.CommandText = """
            $global:DrillReads = 0
            $member = [pscustomobject]@{ Station = 'North relay'; Policy = [pscustomobject]@{ Retries = 3 } }
            $member | Add-Member ScriptProperty Deferred { $global:DrillReads++; 'bad' }
            [ordered]@{ "North's uplink" = $member; 'North spare' = [pscustomobject]@{ Station = 'Other relay' } }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.CurrentInspectorSnapshot is { IsPreview: false });
        var parent = runspace.SelectedInspectorTarget;
        var revision = runspace.LatestExecutionRequestId;
        var transcript = runspace.TranscriptBlocks.ToArray();
        runspace.CommandText = "$unfinished |";
        runspace.InspectorSearchText = "North's uplink";
        var member = await FindInlineRowAsync(list, "North's uplink");
        Assert.True(member.Focus());
        window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
        Assert.Null(member.ContextMenu);
        window.KeyRelease(Key.F10, RawInputModifiers.None, PhysicalKey.F10, null);
        var drill = await MenuOptionAsync(member, "Inspect as Object");
        var menuHost = TopLevel.GetTopLevel(drill)!;
        var actions = member.ContextMenu!.Items.OfType<MenuItem>().ToArray();
        for (var step = 0; step < actions.Length && !drill.IsSelected; step++)
        {
            var previous = actions.FirstOrDefault(option => option.IsSelected);
            Press(menuHost, Key.Down, PhysicalKey.ArrowDown);
            await UiTestHost.WaitForAsync(() => actions.Any(option => option.IsSelected && !ReferenceEquals(previous, option)));
        }
        Assert.True(drill.IsSelected);
        Press(menuHost, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => back.IsEffectivelyVisible && runspace.InspectorEntries.Any(entry => entry.Name == "Station"));
        var memberTarget = runspace.SelectedInspectorTarget;
        Assert.Equal("North relay", Assert.Single(runspace.InspectorEntries, entry => entry.Name == "Station").DisplayValue);
        Assert.Equal("", runspace.InspectorSearchText);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-root-member-drill.png", shell.ContentRoot)));

        var policy = FindSheetRow(list, "Policy")!;
        Click(policy, MouseButton.Right);
        Click(await MenuOptionAsync(policy, "Inspect as Object"));
        await UiTestHost.WaitForAsync(() => runspace.InspectorEntries.Any(entry => entry.Name == "Retries"));
        Assert.Equal("3", Assert.Single(runspace.InspectorEntries, entry => entry.Name == "Retries").DisplayValue);

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !back.IsEffectivelyVisible);
        vm.SelectedRunspace = runspace;
        await UiTestHost.WaitForAsync(() => back.IsEffectivelyVisible);
        Assert.True(back.Focus());
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedInspectorTarget, memberTarget) &&
            runspace.SelectedPropertyPath == "$.Policy");
        Click(back);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedInspectorTarget, parent) &&
            runspace.SelectedPropertyPath == "$['North''s uplink']");
        Assert.False(back.IsEffectivelyVisible);
        Assert.Equal("North's uplink", runspace.InspectorSearchText);
        Assert.Equal(revision, runspace.LatestExecutionRequestId);
        Assert.Equal("$unfinished |", runspace.CommandText);
        Assert.Equal(transcript, runspace.TranscriptBlocks.ToArray());
        Assert.Equal(0, Assert.IsType<PowerShellSession>(runspace.Session).NativeRunspace.SessionStateProxy.PSVariable.GetValue("DrillReads"));
    }

    [AvaloniaFact]
    public async Task MemberDrillRejectsScalarAndStaleActionsAndEndsOnNewOutput()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var back = inspector.FindControl<Button>("InspectorReturnToParent")!;
        runspace.CommandText = "[ordered]@{ Scalar = 'text'; Member = [pscustomobject]@{ Enabled = $true } }";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.CurrentInspectorSnapshot is { IsPreview: false });
        var parent = runspace.SelectedInspectorTarget;
        var scalar = await FindInlineRowAsync(list, "Scalar");
        Click(scalar, MouseButton.Right);
        await MenuOptionAsync(scalar, "View Captured Value");
        Assert.DoesNotContain(scalar.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Inspect as Object"));
        scalar.ContextMenu.Close();

        var member = await FindInlineRowAsync(list, "Member");
        Click(member, MouseButton.Right);
        var stale = await MenuOptionAsync(member, "Inspect as Object");
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => member.ContextMenu?.IsOpen != true);
        stale.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Same(parent, runspace.SelectedInspectorTarget);
        Assert.False(runspace.CanReturnInspectorParent);
        vm.SelectedRunspace = runspace;

        member = await FindInlineRowAsync(list, "Member");
        Click(member, MouseButton.Right);
        Click(await MenuOptionAsync(member, "Inspect as Object"));
        await UiTestHost.WaitForAsync(() => back.IsEffectivelyVisible && runspace.InspectorEntries.Any(entry => entry.Name == "Enabled"));
        runspace.CommandText = "[pscustomobject]@{ Fresh = 42 }";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.InspectorEntries.Any(entry => entry.Name == "Fresh"));
        Assert.False(runspace.CanReturnInspectorParent);
        Assert.False(back.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task StoresExactNestedValueAndPreservesTheCommandAndExistingVariables()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1050;
        window.Height = 760;
        window.SetInspectorPaneWidth(260);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        runspace.CommandText = """
            $value = 'keep this'
            $plan = [pscustomobject]@{ Station = 'North relay'; Retries = 3 }
            [ordered]@{ Route = [pscustomobject]@{ 'Retry plan' = $plan } }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.PropertyTree.Count == 1);
        var variables = Assert.IsType<PowerShellSession>(runspace.Session).NativeRunspace.SessionStateProxy.PSVariable;
        var original = PSObject.AsPSObject(variables.GetValue("plan"));
        runspace.CommandText = "$unfinished |";
        var transcript = runspace.TranscriptBlocks.ToArray();
        runspace.InspectorSearchText = "Retry plan";
        var row = await FindInlineRowAsync(list, "Retry plan");
        Assert.True(row.Focus());
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        var action = await MenuOptionAsync(row, StoreValueAction);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-store-value-menu.png", shell.ContentRoot)));
        Click(action);
        var dialog = Assert.Single(window.OwnedWindows.OfType<ResultVariableWindow>());
        var input = dialog.FindControl<TextBox>("VariableInput")!;
        var store = dialog.FindControl<Button>("StoreResultButton")!;
        await UiTestHost.WaitForAsync(() => input.IsFocused && store.Bounds.Width > 0);
        Click(store);
        await UiTestHost.WaitForAsync(() => dialog.FindControl<TextBlock>("VariableFeedback")!.Text?.Contains("already exists", StringComparison.Ordinal) == true);
        Assert.Equal("keep this", variables.GetValue("value"));
        input.Text = "$savedPlan";
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "inspector-store-nested-value.png", shell.ContentRoot)));
        Click(store);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.StatusText.Contains("$savedPlan", StringComparison.Ordinal));
        var stored = PSObject.AsPSObject(variables.GetValue("savedPlan"));
        Assert.Same(original, stored);
        Assert.Equal(3, stored.Properties["Retries"].Value);
        Assert.Equal("$unfinished |", runspace.CommandText);
        Assert.Equal(transcript, runspace.TranscriptBlocks.ToArray());
    }

    [AvaloniaFact]
    public async Task StoresCapturedNullButNotRedactedOrUnreadPropertiesAndRetiresStaleDialogs()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        runspace.CommandText = """
            $global:psaInspectorReads = 0
            $item = [pscustomobject]@{ Missing = $null; Secret = [System.Security.SecureString]::new() }
            $item | Add-Member -MemberType ScriptProperty -Name Deferred -Value { $global:psaInspectorReads++; 99 }
            $item
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && FindSheetRow(list, "Missing") is { Bounds.Height: > 0 });
        var variables = Assert.IsType<PowerShellSession>(runspace.Session).NativeRunspace.SessionStateProxy.PSVariable;

        foreach (var name in new[] { "Deferred", "Secret" })
        {
            var protectedRow = FindSheetRow(list, name)!;
            Click(protectedRow, MouseButton.Right);
            await MenuOptionAsync(protectedRow, "Copy Path");
            Assert.DoesNotContain(protectedRow.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, StoreValueAction));
            protectedRow.ContextMenu.Close();
        }

        var dialog = await OpenMissingAsync();
        var store = dialog.FindControl<Button>("StoreResultButton")!;
        await UiTestHost.WaitForAsync(() => store.Bounds.Width > 0);
        Click(store);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.StatusText.Contains("$value", StringComparison.Ordinal));
        Assert.Null(Assert.IsType<PSVariable>(variables.Get("value")).Value);

        dialog = await OpenMissingAsync();
        dialog.FindControl<TextBox>("VariableInput")!.Text = "$staleValue";
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var other = vm.SelectedRunspace!;
        Assert.NotSame(runspace, other);
        vm.SelectedRunspace = runspace;
        store = dialog.FindControl<Button>("StoreResultButton")!;
        await UiTestHost.WaitForAsync(() => store.Bounds.Width > 0);
        Click(store);
        await UiTestHost.WaitForAsync(() => dialog.FindControl<TextBlock>("VariableFeedback")!.Text?.Contains("changed", StringComparison.Ordinal) == true);
        Assert.Null(variables.Get("staleValue"));
        Assert.Null(Assert.IsType<PowerShellSession>(other.Session).NativeRunspace.SessionStateProxy.PSVariable.Get("staleValue"));
        Assert.Equal(0, variables.GetValue("psaInspectorReads"));
        dialog.Close();

        async Task<ResultVariableWindow> OpenMissingAsync()
        {
            var missing = FindSheetRow(list, "Missing")!;
            Click(missing, MouseButton.Right);
            Click(await MenuOptionAsync(missing, StoreValueAction));
            return Assert.Single(window.OwnedWindows.OfType<ResultVariableWindow>());
        }
    }

    [AvaloniaFact]
    public async Task SheetMenuShowsExactMultilineValueAndKeepsTheCompactLayout()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        window.SetInspectorPaneWidth(220);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var details = inspector.FindControl<ToggleButton>("InspectorDetailsToggle")!;
        var owner = shell.ViewModel;
        var runspace = Assert.Single(owner.Runspaces);
        var clipboard = window.Clipboard!;
        runspace.CommandText = "[pscustomobject]@{ Name = 'North relay'; Report = '" + Report + "' }";
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && FindSheetRow(list, "Report") is { Bounds.Height: > 0 });
        var snapshot = runspace.CurrentInspectorSnapshot;
        var row = FindSheetRow(list, "Report")!;
        Click(FindSheetRow(list, "Name")!);
        Click(row, MouseButton.Right);
        Click(await MenuOptionAsync(row, "Copy Path"));
        Assert.Equal("$.Report", await clipboard.TryGetTextAsync());

        Click(row);
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        Click(await MenuOptionAsync(row, "View Captured Value"));
        var (flyout, content, text) = await GetViewerAsync(inspector);
        Assert.Equal(Report, text.Text);
        Assert.True(text.IsReadOnly);
        Assert.Equal("$.Report", UiTestHost.FindRequiredDescendant<TextBlock>(content, "InspectorRowValuePath").Text);
        Assert.NotEqual(true, details.IsChecked);
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
        Assert.Equal(new Size(700, 560), window.ClientSize);
        Assert.True(new Rect(window.ClientSize).Inflate(1).Contains(new Rect(content.TranslatePoint(default, window)!.Value, content.Bounds.Size)));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-row-captured-value-220.png", shell.ContentRoot)));
        Click(UiTestHost.FindRequiredDescendant<Button>(content, "InspectorCopyFullValue"));
        Assert.Equal(Report, await clipboard.TryGetTextAsync());
        Press(TopLevel.GetTopLevel(content)!, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && row.IsKeyboardFocusWithin);

        // A row menu must not blur an edit and apply its draft as a side effect.
        Press(window, Key.Enter, PhysicalKey.Enter);
        var entry = Assert.IsType<PropertyEntryViewModel>(row.DataContext);
        await UiTestHost.WaitForAsync(() => entry.IsEditing && row.IsKeyboardFocusWithin);
        window.KeyTextInput("unsaved report draft");
        Click(FindSheetRow(list, "Name")!, MouseButton.Right);
        Assert.Null(FindSheetRow(list, "Name")!.ContextMenu);
        Assert.True(entry.IsEditing);
        Assert.Equal("unsaved report draft", entry.EditableText);
        Assert.Equal(Report, entry.DisplayValue);
        Press(window, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !entry.IsEditing);

        Click(row, MouseButton.Right);
        var old = await MenuOptionAsync(row, "Copy Value");
        await clipboard.SetTextAsync("keep");
        await owner.NewRunspaceCommand.ExecuteAsync(null);
        Assert.False(row.ContextMenu?.IsOpen ?? false);
        old.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal("keep", await clipboard.TryGetTextAsync());
    }

    [AvaloniaFact]
    public async Task TreeMenuUsesTheNestedPathAndViewerRetiresWhenTheFilterChanges()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1000;
        window.Height = 720;
        window.SetInspectorPaneWidth(220);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var tree = inspector.FindControl<TreeView>("InspectorDetailsTree")!;
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var clipboard = window.Clipboard!;
        runspace.CommandText = "[ordered]@{ Plan = [pscustomobject]@{ 'Retry status' = '" + Report + "' } }";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.PropertyTree.Count == 1);
        runspace.InspectorSearchText = "Retry status";
        var inline = await FindInlineRowAsync(list, "Retry status");
        Click(inline, MouseButton.Right);
        Click(await MenuOptionAsync(inline, "Reveal in Details Tree"));
        var row = await FindNestedRowAsync(tree, "Retry status");
        var node = Assert.IsType<PropertyNodeViewModel>(row.DataContext);
        var header = row.GetVisualDescendants().OfType<Control>().Single(control =>
            control.Name == "PART_Header" && ReferenceEquals(control.TemplatedParent, row));
        var snapshot = runspace.CurrentInspectorSnapshot;
        Assert.True(row.Focus());
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        Click(await MenuOptionAsync(header, "Copy Name"));
        Assert.Equal("Retry status", await clipboard.TryGetTextAsync());
        Click(header, MouseButton.Right);
        Click(await MenuOptionAsync(header, "View Captured Value"));
        var (flyout, content, text) = await GetViewerAsync(inspector);
        Assert.Equal(node.CapturedPath, UiTestHost.FindRequiredDescendant<TextBlock>(content, "InspectorRowValuePath").Text);
        Assert.Equal(Report, text.Text);
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-tree-captured-value-220.png", shell.ContentRoot)));

        var oldCopy = UiTestHost.FindRequiredDescendant<Button>(content, "InspectorCopyFullValue");
        await clipboard.SetTextAsync("retired");
        runspace.InspectorSearchText = "no such attribute";
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen);
        oldCopy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("retired", await clipboard.TryGetTextAsync());
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
    }

    [AvaloniaFact]
    public async Task DockedViewerShowsDeferredTextWithoutReadingTheGetterAndClosesOnUndock()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1050;
        window.Height = window.MinHeight;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var dock = workspace.FindControl<Border>("OutputPropertiesPane")!;
        var probe = new InspectorCopyUiTests.GetterProbe();
        const string property = nameof(InspectorCopyUiTests.GetterProbe.Deferred);
        var target = new InspectorTargetViewModel("Deferred report", probe, "Output", "Fixture", "Deferred report");
        runspace.InspectorTargets.Add(target);
        runspace.SelectedInspectorTarget = target;
        runspace.PreferredOutputPropertiesWidth = 220;
        runspace.IsPropertiesDockedInOutput = true;
        await UiTestHost.WaitForAsync(() => dock.IsEffectivelyVisible && dock.Bounds.Width == 220 &&
            runspace.CurrentInspectorSnapshot is { IsPreview: false });
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(dock);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        await UiTestHost.WaitForAsync(() => FindSheetRow(list, property) is { Bounds.Height: > 0 });
        var row = FindSheetRow(list, property)!;
        var entry = Assert.IsType<PropertyEntryViewModel>(row.DataContext);
        Assert.Contains("Not read", entry.DisplayValue);
        var capture = runspace.CurrentInspectorSnapshot;
        var listBounds = new Rect(list.TranslatePoint(default, window)!.Value, list.Bounds.Size);
        var rowBounds = new Rect(row.TranslatePoint(default, window)!.Value, row.Bounds.Size);
        Assert.True(listBounds.Inflate(1).Contains(rowBounds), $"List {listBounds}; row {rowBounds}; dock {dock.Bounds}.");
        Click(row, MouseButton.Right);
        Click(await MenuOptionAsync(row, "View Captured Value"));
        var (flyout, _, text) = await GetViewerAsync(inspector);
        Assert.Contains("Not read", text.Text);
        Assert.Equal(0, probe.GetReadCount());
        Assert.Same(capture, runspace.CurrentInspectorSnapshot);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-docked-captured-value-220.png", shell.ContentRoot)));
        runspace.IsPropertiesDockedInOutput = false;
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && !dock.IsEffectivelyVisible);
        Assert.Equal(0, probe.GetReadCount());
    }

    private static ListBoxItem? FindSheetRow(ListBox list, string name) => list.GetVisualDescendants().OfType<ListBoxItem>()
        .FirstOrDefault(row => row.IsEffectivelyVisible && row.DataContext is PropertyEntryViewModel entry && entry.Name == name);

    private static async Task<ListBoxItem> FindInlineRowAsync(ListBox list, string name)
    {
        ListBoxItem? row = null;
        await UiTestHost.WaitForAsync(() => (row = list.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault(item =>
            item.IsEffectivelyVisible && item.DataContext is InspectorInlineRowViewModel entry && entry.Name == name)) is { Bounds.Height: > 0 });
        return row!;
    }

    private static async Task<TreeViewItem> FindNestedRowAsync(TreeView tree, string name)
    {
        TreeViewItem? row = null;
        await UiTestHost.WaitForAsync(() => (row = tree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(item =>
            item.IsEffectivelyVisible && item.DataContext is PropertyNodeViewModel node && node.Name == name)) is { Bounds.Height: > 0 });
        return row!;
    }

    private static async Task<MenuItem> MenuOptionAsync(Control anchor, string label)
    {
        MenuItem? item = null;
        await UiTestHost.WaitForAsync(() => anchor.ContextMenu is { IsOpen: true } menu &&
            (item = menu.Items.OfType<MenuItem>().SingleOrDefault(option => Equals(option.Header, label))) is { Bounds.Width: > 0 });
        return item!;
    }

    private static async Task<(Flyout Flyout, Control Content, TextBox Text)> GetViewerAsync(InspectorToolView inspector)
    {
        var flyout = Assert.IsType<Flyout>(inspector.Resources["InspectorRowValueFlyout"]);
        await UiTestHost.WaitForAsync(() => flyout.IsOpen);
        var content = Assert.IsType<StackPanel>(flyout.Content);
        var text = UiTestHost.FindRequiredDescendant<TextBox>(content, "InspectorRowValueText");
        await UiTestHost.WaitForAsync(() => text.IsFocused && text.Bounds.Width > 0);
        return (flyout, content, text);
    }

    private static void Click(Control control, MouseButton button = MouseButton.Left)
    {
        var host = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), host)!.Value;
        host.MouseDown(point, button);
        host.MouseUp(point, button);
    }

    private static void Press(TopLevel host, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        host.KeyPress(key, modifiers, physical, null);
        host.KeyRelease(key, modifiers, physical, null);
    }
}
