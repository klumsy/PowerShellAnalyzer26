using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    internal void RevealProducingCommand(RunspaceTabViewModel owner, ConsoleTranscriptBlockViewModel block)
    {
        if (!OwnsCommand()) return;
        CloseConsoleFind(restoreFocus: false);
        RevealRunspaceRequested?.Invoke();
        owner.IsConsoleScrollPaused = true;
        owner.SelectedWorkspaceTab = RunspaceWorkspaceTab.Console;
        _restoringConsoleScrollback = null;
        block.IsExpanded = true;
        owner.SelectTranscriptBlock(block);

        Dispatcher.UIThread.Post(() =>
        {
            if (!OwnsCommand() || owner.SelectedWorkspaceTab != RunspaceWorkspaceTab.Console ||
                !owner.IsConsoleScrollPaused || !ReferenceEquals(owner.SelectedTranscriptBlock, block) ||
                !TranscriptHistoryList.IsEffectivelyVisible ||
                !ReferenceEquals(TranscriptHistoryList.ItemsSource, owner.TranscriptBlocks)) return;

            if (TranscriptHistoryList.ContainerFromItem(block) is { } container &&
                container.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text => text.Name == "TranscriptHeaderText") is { } header)
            {
                container.Focus(NavigationMethod.Tab);
                header.BringIntoView();
            }
            else
            {
                TranscriptHistoryList.Focus(NavigationMethod.Tab);
                TranscriptHistoryList.ScrollIntoView(block);
            }
        }, DispatcherPriority.Loaded);

        bool OwnsCommand() => !owner.IsRetired && ReferenceEquals(_trackedRunspace, owner) &&
            ReferenceEquals(owner.FindConsoleCommand(block.ConsoleExecutionId), block);
    }

    private async void OnTranscriptCapturedOutputClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ConsoleTranscriptBlockViewModel block } ||
            _trackedRunspace is not { SelectedWorkspaceTab: RunspaceWorkspaceTab.Console, IsRetired: false } owner ||
            owner.FindRecordedOutput(block) is not { } run || this.FindAncestorOfType<MainWindow>() is not { } window) return;

        e.Handled = true;
        await window.ShowOutputHistoryAsync(run);
    }
}
