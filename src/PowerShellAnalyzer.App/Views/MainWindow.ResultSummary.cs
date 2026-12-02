using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private ResultSummaryWindow? _resultSummaryWindow;

    private async void OnSummarizeGroupedResultsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel { SelectedRunspace: { } runspace })
            await ShowResultSummaryAsync(runspace);
    }

    internal async Task ShowResultSummaryAsync(RunspaceTabViewModel runspace,
        HierarchicalTreeDataGridSource<ResultTreeNodeViewModel>? source = null, ResultTreeNodeViewModel? group = null)
    {
        if (!IsVisible || DataContext is not MainWindowViewModel owner ||
            owner.CaptureGroupedResultSummary(runspace, source, group) is not { } capture) return;

        _resultSummaryWindow?.Close();
        var draft = new ResultSummaryDraft(capture);
        var window = new ResultSummaryWindow(draft);
        _resultSummaryWindow = window;
        owner.PropertyChanged += OnOwnerChanged;
        runspace.PropertyChanged += OnRunspaceChanged;
        DataContextChanged += Retire;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_resultSummaryWindow, window)) _resultSummaryWindow = null;
            owner.PropertyChanged -= OnOwnerChanged;
            runspace.PropertyChanged -= OnRunspaceChanged;
            DataContextChanged -= Retire;
            draft.Dispose();
        };
        window.Show(this);
        await draft.LoadAsync();

        void OnOwnerChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainWindowViewModel.SelectedRunspace)) Retire(sender, e);
        }
        void OnRunspaceChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(RunspaceTabViewModel.SelectedWorkspaceTab) or nameof(RunspaceTabViewModel.IsBusy) or
                nameof(RunspaceTabViewModel.GroupedResultsTreeSource) or nameof(RunspaceTabViewModel.ShowGroupedResults)) Retire(sender, e);
        }
        void Retire(object? sender, EventArgs e) => window.Close();
    }
}
