using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private void OnRunspaceStripSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, RunspaceStrip) && RunspaceStrip.SelectedItem is RunspaceTabViewModel selected)
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(RunspaceStrip.SelectedItem, selected)) RunspaceStrip.ScrollIntoView(selected);
            }, DispatcherPriority.Loaded);
    }

    private async void OnRunspaceTabCloseClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { DataContext: RunspaceTabViewModel tab } && this.FindAncestorOfType<MainWindow>() is { } window)
            await window.ShowRunspaceActionAsync(tab, RunspaceAction.Close);
    }

    private void OnRunspaceTabContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Border { DataContext: RunspaceTabViewModel tab } anchor || _viewModel is not { } model ||
            this.FindAncestorOfType<MainWindow>() is not { } window) return;

        e.Handled = true;
        var menu = new ContextMenu();
        Add("Rename Runspace...", RunspaceAction.Rename, model.CanRenameRunspace(tab));
        Add("Reset Runspace...", RunspaceAction.Reset, model.CanRemoveRunspace(tab, reset: true));
        Add("Close Runspace...", RunspaceAction.Close, model.CanRemoveRunspace(tab, reset: false));
        anchor.ContextMenu = menu;
        menu.Open(anchor);

        void Add(string caption, RunspaceAction action, bool enabled)
        {
            var item = new MenuItem { Header = caption, IsEnabled = enabled };
            item.Click += async (_, _) => await window.ShowRunspaceActionAsync(tab, action);
            menu.Items.Add(item);
        }
    }
}
