using System.ComponentModel;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DebuggerToolView
{
    private readonly WatchSetFileTransfer _watchSetTransfer = new();

    private async void OnImportWatchSetClick(object? sender, RoutedEventArgs e) => await TransferWatchSetAsync(export: false);
    private async void OnExportWatchSetClick(object? sender, RoutedEventArgs e) => await TransferWatchSetAsync(export: true);

    internal async Task TransferWatchSetAsync(bool export)
    {
        if (DataContext is not MainWindowViewModel { SelectedRunspace: { } runspace } owner ||
            this.FindAncestorOfType<MainWindow>() is not { } window)
            return;
        if (!owner.CanTransferWatchSet(runspace))
        {
            owner.ReportWatchSetStatus(runspace, "Finish the current Watch action before importing or exporting a set.");
            return;
        }
        owner.PropertyChanged += OnContextChanged;
        DataContextChanged += Retire;
        DetachedFromVisualTree += Retire;
        try
        {
            await _watchSetTransfer.RunAsync(window, export, () => window.PickWatchSetFileAsync(owner, export),
                () => ReferenceEquals(DataContext, owner) && owner.CanTransferWatchSet(runspace),
                () => MainWindowViewModel.CaptureWatchSet(runspace), set => owner.MergeWatchSet(runspace, set),
                message => owner.ReportWatchSetStatus(runspace, message));
        }
        finally
        {
            owner.PropertyChanged -= OnContextChanged;
            DataContextChanged -= Retire;
            DetachedFromVisualTree -= Retire;
        }

        void OnContextChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(MainWindowViewModel.SelectedRunspace)) _watchSetTransfer.Cancel();
        }
        void Retire(object? sender, EventArgs args) => _watchSetTransfer.Cancel();
    }
}
