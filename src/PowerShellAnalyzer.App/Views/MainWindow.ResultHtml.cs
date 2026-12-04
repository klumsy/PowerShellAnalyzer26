using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private bool _htmlTransferActive;

    private async void OnPreviewResultsHtmlClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel { SelectedRunspace: { } runspace }) await ShowResultsHtmlAsync(runspace);
    }

    internal async Task ShowResultsHtmlAsync(RunspaceTabViewModel runspace,
        HierarchicalTreeDataGridSource<ResultTreeNodeViewModel>? source = null, ResultTreeNodeViewModel? group = null,
        IReadOnlyList<ResultTableRow>? selectedRows = null, CancellationToken selectionLifetime = default)
    {
        if (!IsVisible || DataContext is not MainWindowViewModel owner) return;
        var retired = false;
        owner.PropertyChanged += OwnerChanged;
        runspace.PropertyChanged += RunspaceChanged;
        try
        {
            await owner.PreviewResultsHtmlAsync(runspace, source, group, () => !retired && IsVisible && ReferenceEquals(DataContext, owner),
                selectedRows, selectionLifetime);
        }
        finally
        {
            owner.PropertyChanged -= OwnerChanged;
            runspace.PropertyChanged -= RunspaceChanged;
        }

        void OwnerChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainWindowViewModel.SelectedRunspace)) retired = true;
        }

        void RunspaceChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(RunspaceTabViewModel.SelectedWorkspaceTab) or nameof(RunspaceTabViewModel.IsBusy) or
                nameof(RunspaceTabViewModel.GroupedResultsTreeSource) or nameof(RunspaceTabViewModel.ShowGroupedResults)) retired = true;
        }
    }

    internal async Task TransferActiveHtmlAsync(bool save)
    {
        if (_htmlTransferActive || !IsVisible ||
            DataContext is not MainWindowViewModel { SelectedRunspace: { HasHtmlCapture: true, IsRetired: false } runspace } owner ||
            runspace.SelectedWorkspaceTab != RunspaceWorkspaceTab.Html) return;

        using var lifetime = new CancellationTokenSource();
        var document = runspace.HtmlDocumentContent;
        var version = runspace.HtmlSurfaceVersion;
        var resultsReport = runspace.HasResultsHtml;
        _htmlTransferActive = true;
        owner.PropertyChanged += OwnerChanged;
        runspace.PropertyChanged += RunspaceChanged;
        DataContextChanged += Retire;
        Closed += Retire;
        try
        {
            if (save)
            {
                var path = await _workspacePicker.PickHtmlExportPathAsync(this, resultsReport);
                if (string.IsNullOrEmpty(path) || !IsCurrent()) return;
                await owner.WriteHtmlCaptureAsync(path, document, lifetime.Token);
                Report($"Saved {Path.GetFileName(path)}.");
            }
            else if (Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(document);
                Report("Copied HTML source.");
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or InvalidOperationException)
        {
            Report(save ? $"Could not save HTML. Choose a new file name. {error.Message}" : $"Could not copy HTML. {error.Message}");
        }
        finally
        {
            owner.PropertyChanged -= OwnerChanged;
            runspace.PropertyChanged -= RunspaceChanged;
            DataContextChanged -= Retire;
            Closed -= Retire;
            _htmlTransferActive = false;
        }

        bool IsCurrent() => !lifetime.IsCancellationRequested && IsVisible && ReferenceEquals(DataContext, owner) &&
            ReferenceEquals(owner.SelectedRunspace, runspace) && !runspace.IsRetired &&
            runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.Html && runspace.HtmlSurfaceVersion == version;

        void Report(string message)
        {
            if (!IsCurrent()) return;
            runspace.StatusText = message;
            owner.StatusText = message;
        }

        void OwnerChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainWindowViewModel.SelectedRunspace)) lifetime.Cancel();
        }

        void RunspaceChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(RunspaceTabViewModel.SelectedWorkspaceTab) or nameof(RunspaceTabViewModel.HtmlSurfaceVersion))
                lifetime.Cancel();
        }

        void Retire(object? sender, EventArgs e) => lifetime.Cancel();
    }
}
