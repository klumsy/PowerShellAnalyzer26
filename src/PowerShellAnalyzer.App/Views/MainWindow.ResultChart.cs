using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private ResultChartWindow? _resultChartWindow;

    private async void OnChartGroupedResultsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel { SelectedRunspace: { } runspace })
            await ShowResultChartAsync(runspace);
    }

    internal async Task ShowResultChartAsync(RunspaceTabViewModel runspace,
        HierarchicalTreeDataGridSource<ResultTreeNodeViewModel>? source = null, ResultTreeNodeViewModel? group = null)
    {
        if (_resultChartWindow is not null || !IsVisible || DataContext is not MainWindowViewModel owner ||
            owner.CaptureGroupedResultChart(runspace, source, group) is not { } review)
            return;

        using var retired = new CancellationTokenSource();
        var window = new ResultChartWindow { DataContext = review.Draft };
        _resultChartWindow = window;
        owner.PropertyChanged += OnOwnerChanged;
        runspace.PropertyChanged += OnRunspaceChanged;
        DataContextChanged += Retire;
        try
        {
            if (await window.ShowDialog<ResultChartSettings?>(this) is { } settings)
                await owner.ApplyGroupedResultChartAsync(review, settings, retired.Token);
        }
        finally
        {
            _resultChartWindow = null;
            owner.PropertyChanged -= OnOwnerChanged;
            runspace.PropertyChanged -= OnRunspaceChanged;
            DataContextChanged -= Retire;
        }

        void OnOwnerChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(MainWindowViewModel.SelectedRunspace)) Retire(sender, args);
        }
        void OnRunspaceChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName is nameof(RunspaceTabViewModel.SelectedWorkspaceTab) or nameof(RunspaceTabViewModel.IsBusy) or
                nameof(RunspaceTabViewModel.GroupedResultsTreeSource) or nameof(RunspaceTabViewModel.ShowGroupedResults)) Retire(sender, args);
        }
        void Retire(object? sender, EventArgs args)
        {
            retired.Cancel();
            if (window.IsVisible) window.Close();
        }
    }
}
