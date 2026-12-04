using System.Management.Automation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorEditUiTests
{
    [AvaloniaFact]
    public async Task StaleStoredNoteEditDoesNotOverwriteTheLiveValue()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        runspace.CommandText = "[pscustomobject]@{ Timeout = 5 }";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.InspectionRequest is null &&
            runspace.SelectedInspectorEntry is { DisplayValue: "5", IsEditable: true });
        var entry = runspace.SelectedInspectorEntry!;
        var bag = Assert.IsType<PSObject>(runspace.CurrentInspectorRawValue);
        Assert.True(entry.BeginEdit());
        entry.EditableText = "25";
        bag.Properties["Timeout"].Value = 13;

        Assert.False(await entry.CommitEditAsync());
        Assert.Equal(13, bag.Properties["Timeout"].Value);
        Assert.Contains("changed", entry.ErrorText, StringComparison.OrdinalIgnoreCase);
        Assert.True(entry.IsEditing);
    }

    [AvaloniaFact]
    public async Task UndoLastStoredEditRestoresOnlyItsRowAndKeepsTheReplUntouched()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        window.SetInspectorPaneWidth(260);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = """
            $global:psaEditGetterCalls = 0
            Update-TypeData -TypeName PSA.StoredEdit -DefaultDisplayPropertySet Station,Timeout
            $relay = [pscustomobject]@{ PSTypeName = 'PSA.StoredEdit'; Station = 'North Quay'; Timeout = 5 }
            $relay | Add-Member ScriptProperty Probe { $global:psaEditGetterCalls++; 7 }
            $relay
            [pscustomobject]@{ Station = 'South Pier'; Timeout = 5 }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.InspectionRequest is null &&
            runspace.InspectorEntries.Any(entry => entry is { Name: "Timeout", DisplayValue: "5" }) &&
            runspace.VisibleResultRows.Count == 2);
        runspace.SelectedResultGrouping = RunspaceTabViewModel.NoResultGrouping;
        var target = Assert.IsType<PSObject>(runspace.CurrentInspectorRawValue);
        var other = Assert.IsType<PSObject>(runspace.ResultRows[1]);
        var command = runspace.LatestExecutionRequestId;
        runspace.CommandText = "Untouched command draft";

        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window, "InspectorPropertiesView");
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        await ClickAsync(window, FindRow(list, "Timeout")!);
        var entry = runspace.SelectedInspectorEntry!;
        Assert.True(entry.BeginEdit());
        entry.EditableText = "25";
        Assert.True(await entry.CommitEditAsync());
        await UiTestHost.WaitForAsync(() => runspace.SelectedInspectorEntry is { Name: "Timeout", DisplayValue: "25" } &&
            runspace.VisibleResultRows.Any(row => row.OutputIndex == 0 && row.Cells.Values.Contains("25")));
        Assert.Equal(25, target.Properties["Timeout"].Value);
        Assert.Equal(5, other.Properties["Timeout"].Value);

        var edited = FindRow(list, "Timeout")!;
        Assert.True(edited.Focus());
        window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
        window.KeyRelease(Key.F10, RawInputModifiers.None, PhysicalKey.F10, null);
        await UiTestHost.WaitForAsync(() => edited.ContextMenu is { IsOpen: true });
        var menu = edited.ContextMenu!;
        var undo = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Undo Last Edit"));
        var popup = TopLevel.GetTopLevel(menu)!;
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(popup, "inspector-undo-stored-edit.png", shell.ContentRoot)));
        await ClickAsync(popup, undo);
        await UiTestHost.WaitForAsync(() => !menu.IsOpen && runspace.InspectionStatus == "Restored Timeout." &&
            runspace.SelectedInspectorEntry is { Name: "Timeout", DisplayValue: "5" } &&
            !runspace.VisibleResultRows.Any(row => row.Cells.Values.Contains("25")));

        Assert.Equal(5, target.Properties["Timeout"].Value);
        Assert.Equal(5, other.Properties["Timeout"].Value);
        Assert.Equal(0, Assert.IsType<PowerShellSession>(runspace.Session).NativeRunspace.SessionStateProxy.GetVariable("psaEditGetterCalls"));
        Assert.Equal(command, runspace.LatestExecutionRequestId);
        Assert.Equal("Untouched command draft", runspace.CommandText);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-restored-stored-edit.png", shell.ContentRoot)));
    }

    [AvaloniaFact]
    public async Task TextEditValidatesCommitsOnceAndPreservesExplicitFocusBehavior()
    {
        using var readback = new GatedEditReadback();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IObjectInspectionService>(readback));
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(shell.Window);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var filter = inspector.FindControl<TextBox>("InspectorPropertyFilter")!;
        var error = inspector.FindControl<TextBlock>("InspectorEditError")!;
        var picker = inspector.FindControl<ComboBox>("InspectorTargetPicker")!;
        await Dispatcher.UIThread.InvokeAsync(() => shell.Window.SetInspectorPaneWidth(220));

        runspace.CommandText = """
            Add-Type -ReferencedAssemblies ([System.Management.Automation.PSObject].Assembly.Location) -TypeDefinition @'
            public sealed class PsaInspectorEditProbe
            {
                private int count = 5;
                public int Count
                {
                    get
                    {
                        if (System.Management.Automation.Runspaces.Runspace.DefaultRunspace != null) CountReads++;
                        return count;
                    }
                    set { count = value > 20 ? 20 : value; Writes++; }
                }
                public int CountReads { get; private set; }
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

        var previous = runspace.SelectedInspectorEntry!;
        var published = new List<string>();
        previous.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(PropertyEntryViewModel.DisplayValue))
            {
                published.Add(previous.DisplayValue);
            }
        };
        var readsBefore = Read("CountReads");
        readback.Arm();
        try
        {
            await ReplaceDraftAsync("25");
            await PressAsync(Key.Enter, PhysicalKey.Enter);
            await readback.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Equal(1, Read("Writes"));
            Assert.False(readback.WasOnDispatcher);
            Assert.Same(previous, runspace.SelectedInspectorEntry);
            Assert.True(previous.IsCommitting);
            Assert.False(previous.IsEditing);
            Assert.False(previous.BeginEdit());
            Assert.Equal("5", previous.DisplayValue);
            Assert.Equal("5", runspace.SelectedPropertyValue);
            Assert.DoesNotContain("25", published);
            Assert.Equal(readsBefore, Read("CountReads"));
        }
        finally
        {
            readback.Release();
        }
        await UiTestHost.WaitForAsync(() => runspace.SelectedInspectorEntry is { Name: "Count", DisplayValue: "20" } &&
            Row("Count")?.IsFocused == true);
        Assert.Equal(1, Read("Writes"));
        Assert.Equal(readsBefore + 1, Read("CountReads"));
        Assert.DoesNotContain("25", published);
        Assert.Equal("20", runspace.SelectedPropertyValue);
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
        await UiTestHost.WaitForAsync(() => runspace.SelectedInspectorEntry is { Name: "Count", DisplayValue: "7" } &&
            filter.IsFocused && Editor() is null);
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

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateEditReadbackDoesNotApplyAfterSwitchingTargetOrRunspace(bool switchRunspace)
    {
        var token = TestContext.Current.CancellationToken;
        using var readback = new GatedEditReadback { IgnoreCancellation = true };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IObjectInspectionService>(readback));
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var secondRunspace = Assert.Single(vm.Runspaces, item => !ReferenceEquals(item, runspace));
        vm.SelectedRunspace = runspace;
        runspace.CommandText = "[pscustomobject]@{ Count = 5 }; [pscustomobject]@{ Count = 9 }";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.InspectionRequest is null &&
            runspace.InspectorTargets.Count == 2 && runspace.SelectedInspectorEntry is { DisplayValue: "5", IsEditable: true });
        var oldSnapshot = runspace.CurrentInspectorSnapshot;
        var oldTarget = runspace.SelectedInspectorTarget;
        var pendingEntry = runspace.SelectedInspectorEntry!;
        Assert.True(pendingEntry.BeginEdit());
        pendingEntry.EditableText = "25";
        readback.Arm();
        var pending = pendingEntry.CommitEditAsync();
        try
        {
            await readback.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.Equal("5", pendingEntry.DisplayValue);
            ObjectInspectionSnapshot? snapshotAfterDetach = null;
            if (switchRunspace)
            {
                vm.SelectedRunspace = secondRunspace;
                snapshotAfterDetach = runspace.CurrentInspectorSnapshot;
            }
            else
            {
                runspace.SelectedInspectorTarget = Assert.Single(runspace.InspectorTargets, item => !ReferenceEquals(item, oldTarget));
            }
            Assert.True(readback.CapturedToken.IsCancellationRequested);
            readback.Release();
            Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(5), token));
            Assert.False(pendingEntry.IsCommitting);
            Assert.Equal("5", pendingEntry.DisplayValue);
            Assert.Empty(secondRunspace.InspectorEntries);
            if (switchRunspace)
            {
                Assert.Same(snapshotAfterDetach, runspace.CurrentInspectorSnapshot);
                Assert.DoesNotContain(runspace.InspectorEntries, entry => entry.DisplayValue == "25");
                Assert.Null(runspace.InspectionRequest);
                Assert.NotEqual("Reading properties...", runspace.InspectionStatus);
            }
            else
            {
                await UiTestHost.WaitForAsync(() => runspace.SelectedInspectorEntry is { DisplayValue: "9" });
                Assert.NotSame(oldSnapshot, runspace.CurrentInspectorSnapshot);
            }
        }
        finally
        {
            readback.Release();
        }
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
        await UiTestHost.WaitForAsync(() => Editor() is null &&
            runspace.SelectedInspectorEntry is { Name: "Mode", DisplayValue: "Tuesday" });
        Assert.Equal(DayOfWeek.Tuesday, value.Properties["Mode"].Value);

        ComboBox? Editor() => list.GetVisualDescendants().OfType<ComboBox>()
            .FirstOrDefault(combo => combo.Classes.Contains("inspector-enum-editor") && combo.IsEffectivelyVisible);
        Task PressAsync(Key key, PhysicalKey physicalKey) => Dispatcher.UIThread.InvokeAsync(() =>
            shell.Window.KeyPress(key, RawInputModifiers.None, physicalKey, null)).GetTask();
    }

    private static ListBoxItem? FindRow(ListBox list, string name) =>
        list.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault(row =>
            row.IsEffectivelyVisible && row.Bounds.Height > 0 && row.DataContext is PropertyEntryViewModel entry && entry.Name == name);

    private sealed class GatedEditReadback : IObjectInspectionService, IDisposable
    {
        private readonly ObjectInspectionService _inner = new();
        private readonly ManualResetEventSlim _release = new();
        private int _armed;

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IgnoreCancellation { get; init; }
        public bool WasOnDispatcher { get; private set; }
        public CancellationToken CapturedToken { get; private set; }

        public void Arm() => Interlocked.Exchange(ref _armed, 1);
        public void Release() => _release.Set();

        public ObjectInspectionSnapshot Inspect(object value, int maxDepth = 3, int maxChildren = 20,
            bool previewOnly = false, CancellationToken cancellationToken = default, bool evaluateDeferred = true)
        {
            if (Interlocked.Exchange(ref _armed, 0) == 1)
            {
                WasOnDispatcher = Dispatcher.UIThread.CheckAccess();
                CapturedToken = cancellationToken;
                Started.TrySetResult();
                if (!_release.Wait(TimeSpan.FromSeconds(10)))
                {
                    throw new TimeoutException("The inspector edit readback was not released.");
                }
                if (IgnoreCancellation)
                {
                    cancellationToken = CancellationToken.None;
                }
            }
            return _inner.Inspect(value, maxDepth, maxChildren, previewOnly, cancellationToken, evaluateDeferred);
        }

        public ObjectInspectionSnapshot? ReadDeferredProperty(object value, ObjectInspectionSnapshot snapshot,
            string propertyName, CancellationToken cancellationToken = default) =>
            _inner.ReadDeferredProperty(value, snapshot, propertyName, cancellationToken);

        public void Dispose() => _release.Dispose();
    }

    private static Task ClickAsync(TopLevel window, Control control) => Dispatcher.UIThread.InvokeAsync(() =>
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 3, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }).GetTask();
}
