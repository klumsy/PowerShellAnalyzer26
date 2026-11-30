using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class ProviderDetailsPropertiesUiTests
{
    [AvaloniaFact]
    public async Task ProviderPropertiesRemainBoundToTheirItemWhenTheInspectorChanges()
    {
        var directory = Directory.CreateTempSubdirectory("psa-provider-details-");
        try
        {
            var token = TestContext.Current.CancellationToken;
            var filePath = Path.Combine(directory.FullName, "frame-report.ps1");
            await File.WriteAllTextAsync(filePath, "# report", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            var runspace = Assert.Single(vm.Runspaces);
            shell.Window.Width = 1040;
            shell.Window.Height = 760;
            var quoted = directory.FullName.Replace("'", "''", StringComparison.Ordinal);
            runspace.CommandText = $"New-PSDrive -Name DetailScope -PSProvider FileSystem -Root '{quoted}' -Scope Global | Out-Null; [pscustomobject]@{{PipelineOnly='separate inspector'}}";
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.InspectorTargets.Any(item => item.SourceKind == "Output"));
            var output = Assert.Single(runspace.InspectorTargets, item => item.SourceKind == "Output");
            await vm.RefreshProvidersCommand.ExecuteAsync(null);
            var drive = Assert.Single(runspace.ProviderItems, item => item.Name == "DetailScope");
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
            runspace.SelectedProvider = drive;
            var workspace = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(shell.Window);
            var grid = workspace.FindControl<DataGrid>("ProviderDetailsGrid")!;
            await UiTestHost.WaitForAsync(() => grid.IsEffectivelyVisible && Rows().Any(row =>
                row.Name == "Name" && row.DisplayValue == "DetailScope"));

            runspace.SelectedInspectorTarget = output;
            runspace.InspectorSearchText = "PipelineOnly";
            await UiTestHost.WaitForAsync(() => runspace.InspectorEntries.Count == 1 &&
                runspace.InspectorEntries[0].DisplayValue == "separate inspector");
            Assert.Contains(Rows(), row => row.Name == "Name" && row.DisplayValue == "DetailScope");
            Assert.DoesNotContain(Rows(), row => row.Name == "PipelineOnly");

            await UiTestHost.WaitForAsync(() => runspace.ProviderChildren.Any(item => item.DisplayPath == filePath));
            runspace.SelectedProviderChild = Assert.Single(runspace.ProviderChildren, item => item.DisplayPath == filePath);
            await UiTestHost.WaitForAsync(() => Rows().Any(row => row.Name == "PSPath" && row.DisplayValue.EndsWith(filePath, StringComparison.Ordinal)));
            Assert.Empty(runspace.InspectorEntries);
            Assert.Contains(Rows(), row => row.Name == "Name" && row.DisplayValue == "frame-report.ps1");
            Assert.Contains(grid.GetVisualDescendants().OfType<TextBlock>(), cell => cell.Text == "frame-report.ps1" && cell.IsEffectivelyVisible);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "provider-details-independent-properties.png", shell.ContentRoot)));

            await vm.RefreshProvidersCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !Rows().Any());
            Assert.Null(runspace.SelectedProvider);
            Assert.Null(runspace.SelectedProviderChild);

            IEnumerable<PropertyEntryViewModel> Rows() => grid.ItemsSource?.OfType<PropertyEntryViewModel>() ?? [];
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task LateProviderPreviewCannotOverwriteNewProviderDetails()
    {
        using var projection = new GatedProviderPreview();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IObjectInspectionService>(projection));
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var token = TestContext.Current.CancellationToken;
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count >= 2);
        var first = runspace.ProviderItems[0];
        var second = runspace.ProviderItems[1];
        projection.Target = first.RawValue;
        try
        {
            runspace.SelectedProvider = first;
            await projection.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.False(projection.UsedDispatcher);

            runspace.SelectedProvider = second;
            await UiTestHost.WaitForAsync(() => runspace.ProviderProperties.Count > 4 &&
                runspace.ProviderProperties.Any(row => row.Name == "Name" && row.DisplayValue == second.Name));
            var current = runspace.ProviderProperties;
            Assert.True(projection.Token.IsCancellationRequested);
            projection.Release();
            await projection.Returning.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Same(current, runspace.ProviderProperties);
            Assert.DoesNotContain(runspace.ProviderProperties, row => row.Name == "StaleProjection");
        }
        finally
        {
            projection.Release();
        }
    }

    private sealed class GatedProviderPreview : IObjectInspectionService, IDisposable
    {
        private readonly ObjectInspectionService _inner = new();
        private readonly ManualResetEventSlim _release = new();

        public object? Target { get; set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Returning { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken Token { get; private set; }
        public bool UsedDispatcher { get; private set; }

        public ObjectInspectionSnapshot Inspect(object value, int maxDepth = 3, int maxChildren = 20,
            bool previewOnly = false, CancellationToken cancellationToken = default, bool evaluateDeferred = true)
        {
            if (!previewOnly || !ReferenceEquals(value, Target))
            {
                return _inner.Inspect(value, maxDepth, maxChildren, previewOnly, cancellationToken, evaluateDeferred);
            }

            Token = cancellationToken;
            UsedDispatcher = Dispatcher.UIThread.CheckAccess();
            Entered.TrySetResult();
            if (!_release.Wait(TimeSpan.FromSeconds(5)))
            {
                throw new TimeoutException("Test did not release the old provider preview.");
            }
            var stale = _inner.Inspect(value, maxDepth, maxChildren, previewOnly: true) with
            {
                SummaryEntries = [new("StaleProjection", "Old provider")],
            };
            Returning.TrySetResult();
            return stale;
        }

        public ObjectInspectionSnapshot? ReadDeferredProperty(object value, ObjectInspectionSnapshot snapshot,
            string propertyName, CancellationToken cancellationToken = default) =>
            _inner.ReadDeferredProperty(value, snapshot, propertyName, cancellationToken);

        public void Release() => _release.Set();
        public void Dispose() => _release.Dispose();
    }
}
