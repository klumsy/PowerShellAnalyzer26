using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private const double ProviderInlineAddressMinimumHeight = 228;
    private bool _compactProviderAddress;
    private bool _compactProviderAddressOpen;

    private void OnProviderAddressPaneSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var compact = e.NewSize.Height is > 0 and < ProviderInlineAddressMinimumHeight;
        if (compact == _compactProviderAddress) return;
        _compactProviderAddress = compact;
        _compactProviderAddressOpen = compact && ProviderAddressHost.IsKeyboardFocusWithin;
        UpdateProviderAddressPresentation();
    }

    private void UpdateProviderAddressPresentation()
    {
        // In shallow panes the editor overlays the grids only while in use, rather than taking their rows.
        Grid.SetRow(ProviderAddressHost, _compactProviderAddress ? 1 : 0);
        ProviderAddressHost.IsVisible = !_compactProviderAddress || _compactProviderAddressOpen;
        ProviderCompactAddressButton.IsVisible = _compactProviderAddress;
    }

    private void OnShowCompactProviderAddressClick(object? sender, RoutedEventArgs e)
    {
        if (_compactProviderAddressOpen) CloseCompactProviderAddress();
        else FocusProviderAddress();
    }

    private void FocusProviderAddress()
    {
        _compactProviderAddressOpen = _compactProviderAddress;
        UpdateProviderAddressPresentation();
        if (ProviderAddressBox.Focus()) ProviderAddressBox.SelectAll();
    }

    private void CloseCompactProviderAddress(bool restoreFocus = false)
    {
        if (!_compactProviderAddressOpen) return;
        var hadFocus = ProviderAddressHost.IsKeyboardFocusWithin;
        _compactProviderAddressOpen = false;
        UpdateProviderAddressPresentation();
        if (restoreFocus && hadFocus && ProviderCompactAddressButton.IsEffectivelyVisible) ProviderCompactAddressButton.Focus();
    }

    private async void OnProviderAddressKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.L && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
        {
            e.Handled = true;
            FocusProviderAddress();
        }
        else if (e.Key == Key.Up && e.KeyModifiers == KeyModifiers.Alt && _trackedRunspace?.CanGoUpProviderAddress == true)
        {
            e.Handled = true;
            await BrowseParentAddressAsync();
        }
        else if (ProviderAddressBox.IsKeyboardFocusWithin && e.KeyModifiers == KeyModifiers.None && _trackedRunspace is { } runspace)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (runspace.CanGoToProviderAddress) await BrowseAddressAsync(runspace.ProviderAddressToBrowse);
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                runspace.ResetProviderAddressDraft();
                CloseCompactProviderAddress(restoreFocus: true);
            }
        }
    }

    private async void OnProviderGoClick(object? sender, RoutedEventArgs e)
    {
        if (_trackedRunspace is { CanGoToProviderAddress: true } runspace) await BrowseAddressAsync(runspace.ProviderAddressToBrowse);
    }

    private async void OnBrowseProviderCurrentLocationClick(object? sender, RoutedEventArgs e) => await BrowseAddressAsync(".");
    private async void OnProviderUpClick(object? sender, RoutedEventArgs e) => await BrowseParentAddressAsync();
    private async void OnProviderBackClick(object? sender, RoutedEventArgs e) => await BrowseProviderHistoryAsync(-1);
    private async void OnProviderForwardClick(object? sender, RoutedEventArgs e) => await BrowseProviderHistoryAsync(1);

    private Task BrowseProviderHistoryAsync(int offset) => _trackedRunspace?.GetProviderVisit(offset) is { } visit
        ? BrowseAddressAsync(visit.Path, visit.Index) : Task.CompletedTask;

    private Task BrowseParentAddressAsync() => _trackedRunspace is { CanGoUpProviderAddress: true,
        SelectedProvider.ParentLocationPath: { } parent } ? BrowseAddressAsync(parent) : Task.CompletedTask;

    private async Task BrowseAddressAsync(string path, int? visit = null)
    {
        if (DataContext is not MainWindowViewModel owner || _trackedRunspace is not { } runspace ||
            _trackedProviderSource is not { } source || await owner.BrowseProviderAddressAsync(runspace, path, visit) is not { } target ||
            !IsCurrent()) return;

        ProviderDetailsTabs.SelectedIndex = target.IsContainer ? 1 : 0;
        CloseCompactProviderAddress(restoreFocus: true);
        Dispatcher.UIThread.Post(() =>
        {
            if (IsCurrent() && source.RowSelection is { SelectedItem: { } item } selection && ReferenceEquals(item, target) &&
                source.Rows.ModelIndexToRowIndex(selection.SelectedIndex) is >= 0 and var index &&
                ProviderTreeGrid.RowsPresenter?.BringIntoView(index, new Rect(0, 0, 1, 1)) is TreeDataGridRow row &&
                IsCurrent() && ReferenceEquals(row.Model, target) && row.Bounds.Height > 0)
                row.BringIntoView(new Rect(0, 0, 1, row.Bounds.Height));
        }, DispatcherPriority.Loaded);

        bool IsCurrent() => ReferenceEquals(DataContext, owner) && ReferenceEquals(_trackedRunspace, runspace) &&
            ReferenceEquals(_trackedProviderSource, source) && ReferenceEquals(runspace.SelectedProvider, target) &&
            runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.ProviderExplorer;
    }
}
