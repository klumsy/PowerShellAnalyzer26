using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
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

    internal async Task SaveActiveResultsHtmlAsync()
    {
        if (!IsVisible || DataContext is not MainWindowViewModel { SelectedRunspace: { ActiveResultsHtml: { } report } runspace } owner ||
            runspace.SelectedWorkspaceTab != RunspaceWorkspaceTab.Html) return;

        var retired = false;
        owner.PropertyChanged += OwnerChanged;
        runspace.PropertyChanged += RunspaceChanged;
        DataContextChanged += ContextChanged;
        try
        {
            var path = await _workspacePicker.PickResultsHtmlPathAsync(this);
            if (!retired && path is not null && IsVisible && ReferenceEquals(DataContext, owner))
                await owner.SaveResultsHtmlAsync(runspace, report, path);
        }
        finally
        {
            owner.PropertyChanged -= OwnerChanged;
            runspace.PropertyChanged -= RunspaceChanged;
            DataContextChanged -= ContextChanged;
        }

        void OwnerChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainWindowViewModel.SelectedRunspace)) retired = true;
        }

        void RunspaceChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(RunspaceTabViewModel.SelectedWorkspaceTab) or nameof(RunspaceTabViewModel.HasResultsHtml)) retired = true;
        }

        void ContextChanged(object? sender, EventArgs e) => retired = true;
    }
}
