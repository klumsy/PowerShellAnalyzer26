using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class OwnedScriptDebuggerWindow
{
    private readonly WatchSetFileTransfer _watchSetTransfer = new();

    internal IWorkspacePathPicker WatchSetPathPicker { get; init; } = new WorkspacePathPicker();

    private async void OnOwnedImportWatchSetClick(object? sender, RoutedEventArgs e) => await TransferWatchSetAsync(export: false);
    private async void OnOwnedExportWatchSetClick(object? sender, RoutedEventArgs e) => await TransferWatchSetAsync(export: true);

    internal Task TransferWatchSetAsync(bool export)
    {
        if (DataContext is not OwnedScriptDebuggerViewModel owner) return Task.CompletedTask;
        if (!owner.CanTransferWatchSet)
        {
            owner.ReportWatchSetStatus("Finish the current Watch action before importing or exporting a set.");
            return Task.CompletedTask;
        }
        return _watchSetTransfer.RunAsync(this, export, () => WatchSetPathPicker.PickDebuggerWatchSetPathAsync(this, export),
            () => ReferenceEquals(DataContext, owner) && owner.CanTransferWatchSet,
            owner.CaptureWatchSet, owner.MergeWatchSet, owner.ReportWatchSetStatus);
    }
}
