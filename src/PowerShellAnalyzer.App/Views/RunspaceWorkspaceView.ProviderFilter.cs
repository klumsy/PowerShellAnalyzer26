using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private void ConfigureProviderChildFilter()
    {
        ProviderChildFilterBar.AddHandler(KeyDownEvent, OnProviderChildFilterKeyDown, RoutingStrategies.Tunnel);
        ProviderChildGrid.AddHandler(KeyDownEvent, OnProviderChildFilterKeyDown, RoutingStrategies.Tunnel);
    }

    internal bool TryFocusProviderChildFilter() =>
        (ProviderTreeGrid.IsKeyboardFocusWithin || ProviderChildGrid.IsKeyboardFocusWithin ||
         ProviderChildFilterBar.IsKeyboardFocusWithin || ProviderChildFilterButton.IsFocused) && OpenProviderChildFilter();

    private bool OpenProviderChildFilter()
    {
        if (_trackedRunspace is not { IsRetired: false, SelectedWorkspaceTab: RunspaceWorkspaceTab.ProviderExplorer,
                SelectedProvider: { IsContainer: true } container } runspace)
            return false;

        var focus = TopLevel.GetTopLevel(this)?.FocusManager;
        ProviderDetailsTabs.SelectedIndex = 1;
        runspace.IsProviderChildFilterOpen = true;
        var origin = focus?.GetFocusedElement();
        if (!FocusFilter())
            Dispatcher.UIThread.Post(() =>
            {
                if (focus?.GetFocusedElement() is null || ReferenceEquals(focus.GetFocusedElement(), origin))
                    FocusFilter();
            }, DispatcherPriority.Loaded);
        return true;

        bool FocusFilter()
        {
            if (!ReferenceEquals(_trackedRunspace, runspace) || !ReferenceEquals(runspace.SelectedProvider, container) ||
                runspace.SelectedWorkspaceTab != RunspaceWorkspaceTab.ProviderExplorer || !runspace.IsProviderChildFilterOpen ||
                !ProviderChildFilterInput.IsEffectivelyVisible || !ProviderChildFilterInput.Focus())
                return false;
            ProviderChildFilterInput.SelectAll();
            return true;
        }
    }

    private void OnOpenProviderChildFilterClick(object? sender, RoutedEventArgs e) => OpenProviderChildFilter();

    private void OnCloseProviderChildFilterClick(object? sender, RoutedEventArgs e) => CloseProviderChildFilter();

    private void CloseProviderChildFilter()
    {
        if (_trackedRunspace is not { IsProviderChildFilterOpen: true } runspace) return;
        runspace.CloseProviderChildFilter();
        ProviderChildGrid.Focus();
    }

    private void OnProviderChildFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || _trackedRunspace is not { IsProviderChildFilterOpen: true } runspace) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseProviderChildFilter();
        }
        else if (e.Key is Key.Down or Key.Enter && ProviderChildFilterInput.IsFocused)
        {
            e.Handled = true;
            if (ReferenceEquals(ProviderChildGrid.ItemsSource, runspace.ProviderChildrenView) &&
                (runspace.SelectedProviderChild ?? runspace.ProviderChildrenView.OfType<ProviderItemViewModel>().FirstOrDefault()) is { } match &&
                runspace.HasVisibleProviderChild(match))
            {
                ProviderChildGrid.SelectedItem = match;
                ProviderChildGrid.ScrollIntoView(match, null);
                ProviderChildGrid.Focus();
            }
        }
    }
}
