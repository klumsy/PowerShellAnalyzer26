using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class WorkbenchSidebarView
{
    private void OnShowDocumentMapClick(object? sender, RoutedEventArgs e) => FocusDocumentMap();

    private void OnReturnToExplorerClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel owner)
            return;
        owner.ShowDocumentMap = false;
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(DataContext, owner) && !owner.ShowDocumentMap)
                FocusExplorer(owner);
        }, DispatcherPriority.Loaded);
    }

    internal void FocusDocumentMap()
    {
        if (DataContext is not MainWindowViewModel owner)
            return;
        owner.ShowDocumentMap = true;
        owner.IsFileExplorerVisible = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(DataContext, owner) && DocumentMapList.IsEffectivelyVisible)
                DocumentMapList.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    private void OnDocumentMapKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || DocumentMapList.ItemCount == 0)
            return;
        if (e.Key == Key.Enter && DataContext is MainWindowViewModel owner &&
            DocumentMapList.SelectedItem is DocumentMapRow row && owner.NavigateToDocumentMapRow(row))
        {
            e.Handled = true;
        }
        else if (e.Key is Key.Up or Key.Down or Key.Home or Key.End)
        {
            var last = DocumentMapList.ItemCount - 1;
            var index = e.Key switch
            {
                Key.Home => 0,
                Key.End => last,
                Key.Up => Math.Max(DocumentMapList.SelectedIndex - 1, 0),
                _ => Math.Min(DocumentMapList.SelectedIndex + 1, last)
            };
            DocumentMapList.SelectedIndex = index;
            DocumentMapList.ScrollIntoView(index);
            e.Handled = true;
        }
    }

    private void OnDocumentMapDoubleTapped(object? sender, TappedEventArgs e)
    {
        var source = e.Source as Control;
        var item = source as ListBoxItem ?? source?.FindAncestorOfType<ListBoxItem>();
        if (item?.DataContext is DocumentMapRow row && DataContext is MainWindowViewModel owner && owner.NavigateToDocumentMapRow(row))
            e.Handled = true;
    }
}
