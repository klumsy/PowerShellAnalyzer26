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

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorSinglePropertyUiTests
{
    private const string Seed = """
        Update-TypeData -TypeName PSA.SingleReadSensor -DefaultDisplayPropertySet Name -Force
        $bag = [pscustomobject]@{ PSTypeName = 'PSA.SingleReadSensor'; Name = 'North Sensor' }
        $bag | Add-Member ScriptProperty Voltage { '42.5 V' }
        $bag | Add-Member ScriptProperty Temperature { '21 C' }
        $bag
        [pscustomobject]@{ Name = 'South Sensor' }
        """;

    [AvaloniaFact]
    public async Task KeyboardReadSelectedFitsTheNarrowSheetAndLeavesBulkReadLiveAvailable()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 900;
        window.Height = 700;
        window.SetInspectorPaneWidth(220);
        var runspace = await SeedAsync(shell.ViewModel);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var readOne = inspector.FindControl<Button>("InspectorReadSelectedButton")!;
        var readAll = inspector.FindControl<Button>("InspectorReadLiveButton")!;
        var notice = inspector.FindControl<PathIcon>("InspectorDeferredNotice")!;
        Assert.False(readOne.IsEffectivelyVisible);
        var voltage = list.GetVisualDescendants().OfType<ListBoxItem>()
            .Single(row => row.DataContext is PropertyEntryViewModel { Name: "Voltage" });
        Click(window, voltage);
        await UiTestHost.WaitForAsync(() => readOne.IsEffectivelyVisible && readOne.Bounds.Width > 0);
        Assert.Equal(220, window.FindControl<Border>("InspectorPane")!.Bounds.Width);
        Assert.InRange(inspector.Bounds.Width, 218, 220);
        Assert.True(Bounds(inspector, readOne).Right <= Bounds(inspector, readAll).Left);
        Assert.True(Bounds(inspector, readAll).Right <= inspector.Bounds.Width);
        Assert.True(notice.IsEffectivelyVisible);
        Assert.True(Bounds(inspector, notice).Right <= Bounds(inspector, readOne).Left);
        Assert.Equal("Some reads can run code.", ToolTip.GetTip(notice));
        Assert.Equal(ToolTip.GetTip(notice), Avalonia.Automation.AutomationProperties.GetName(notice));
        Assert.False(inspector.FindControl<TextBlock>("InspectorLoadStatus")!.IsEffectivelyVisible);
        Assert.True(readOne.Focus(NavigationMethod.Tab));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-read-selected-220.png", shell.ContentRoot)));
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);

        await UiTestHost.WaitForAsync(() => runspace.SelectedInspectorEntry is { Name: "Voltage", DisplayValue: "42.5 V" } &&
            !readOne.IsEffectivelyVisible && readAll.IsEffectivelyVisible);
        Assert.True(Row(runspace, "Temperature").CanReadLive);
        Assert.Equal("$.Voltage", runspace.SelectedPropertyPath);
        Assert.Equal("42.5 V", runspace.SelectedPropertyValue);
        Assert.Contains("Voltage=42.5 V", runspace.InspectorRawText, StringComparison.Ordinal);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-read-selected-captured-220.png", shell.ContentRoot)));

        Click(window, readAll);
        await UiTestHost.WaitForAsync(() => Row(runspace, "Temperature").DisplayValue == "21 C" && !readAll.IsEffectivelyVisible);
        Assert.Equal("42.5 V", Row(runspace, "Voltage").DisplayValue);
    }

    [AvaloniaTheory]
    [InlineData("row")]
    [InlineData("runspace")]
    [InlineData("target")]
    public async Task LateSingleReadNeverAppliesAfterItsSelectionWasRetired(string change)
    {
        var ct = TestContext.Current.CancellationToken;
        using var projection = new GatedSingleRead();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IObjectInspectionService>(projection));
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var secondRunspace = Assert.Single(vm.Runspaces, item => !ReferenceEquals(item, runspace));
        vm.SelectedRunspace = runspace;
        await SeedAsync(vm);
        var target = runspace.SelectedInspectorTarget!;
        var pendingRow = Row(runspace, "Voltage");
        runspace.SelectedInspectorEntry = pendingRow;
        var original = runspace.CurrentInspectorSnapshot;
        var pending = vm.ReadSelectedInspectorPropertyAsync();

        try
        {
            await projection.Acquired.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.False(projection.WasOnDispatcher);
            switch (change)
            {
                case "row":
                    runspace.SelectedInspectorEntry = Row(runspace, "Temperature");
                    runspace.SelectedInspectorEntry = pendingRow;
                    break;
                case "runspace":
                    vm.SelectedRunspace = secondRunspace;
                    vm.SelectedRunspace = runspace;
                    break;
                default:
                    runspace.SelectedInspectorTarget = runspace.InspectorTargets.Single(item => !ReferenceEquals(item, target));
                    break;
            }

            Assert.True(projection.CapturedToken.IsCancellationRequested);
            projection.Release();
            Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(5), ct));
            if (change == "target")
            {
                await UiTestHost.WaitForAsync(() => runspace.CurrentInspectorSnapshot is { IsPreview: false } &&
                    runspace.InspectorEntries.SingleOrDefault()?.DisplayValue == "South Sensor");
                Assert.DoesNotContain("42.5 V", runspace.InspectorRawText, StringComparison.Ordinal);
            }
            else if (change == "runspace")
            {
                runspace.SelectedInspectorTarget = target;
                await UiTestHost.WaitForAsync(() => runspace.InspectorEntries.Any(row => row.Name == "Voltage" && row.CanReadLive));
                Assert.DoesNotContain("42.5 V", runspace.InspectorRawText, StringComparison.Ordinal);
            }
            else
            {
                Assert.Same(original, runspace.CurrentInspectorSnapshot);
                Assert.Same(pendingRow, Row(runspace, "Voltage"));
                Assert.True(pendingRow.CanReadLive);
            }
            Assert.Empty(secondRunspace.InspectorEntries);
        }
        finally
        {
            projection.Release();
        }
    }

    private static async Task<RunspaceTabViewModel> SeedAsync(MainWindowViewModel viewModel)
    {
        var runspace = viewModel.SelectedRunspace!;
        runspace.CommandText = Seed;
        await viewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.InspectorTargets.Count == 2);
        runspace.SelectedInspectorTarget = runspace.InspectorTargets[0];
        await UiTestHost.WaitForAsync(() => runspace.CurrentInspectorSnapshot is { IsPreview: false } &&
            runspace.InspectorEntries.Any(row => row.Name == "Voltage" && row.CanReadLive));
        return runspace;
    }

    private static PropertyEntryViewModel Row(RunspaceTabViewModel runspace, string name) =>
        Assert.Single(runspace.InspectorEntries, row => row.Name == name);

    private static Rect Bounds(Control reference, Control control) => new(control.TranslatePoint(default, reference)!.Value, control.Bounds.Size);

    private static void Click(Window window, Control control)
    {
        var point = Bounds(window, control).Center;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private sealed class GatedSingleRead : IObjectInspectionService, IDisposable
    {
        private readonly ObjectInspectionService _inner = new();
        private readonly ManualResetEventSlim _release = new();
        public TaskCompletionSource Acquired { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken CapturedToken { get; private set; }
        public bool WasOnDispatcher { get; private set; }

        public ObjectInspectionSnapshot Inspect(object value, int maxDepth = 3, int maxChildren = 20,
            bool previewOnly = false, CancellationToken cancellationToken = default, bool evaluateDeferred = true) =>
            _inner.Inspect(value, maxDepth, maxChildren, previewOnly, cancellationToken, evaluateDeferred);

        public ObjectInspectionSnapshot? ReadDeferredProperty(object value, ObjectInspectionSnapshot snapshot,
            string propertyName, CancellationToken cancellationToken = default)
        {
            var result = _inner.ReadDeferredProperty(value, snapshot, propertyName, cancellationToken);
            CapturedToken = cancellationToken;
            WasOnDispatcher = Dispatcher.UIThread.CheckAccess();
            Acquired.TrySetResult();
            return _release.Wait(TimeSpan.FromSeconds(5)) ? result : throw new TimeoutException("Test did not release the read.");
        }

        public void Release() => _release.Set();

        public void Dispose() => _release.Dispose();
    }
}
