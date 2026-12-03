using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class OwnedScriptDebuggerWindow
{
    private bool _bindingOwnedWatches;

    private void BindOwnedWatches()
    {
        // DataGrid resets selection on ItemsSource replacement; the filtered selection belongs to the model.
        _bindingOwnedWatches = true;
        try
        {
            var rows = _debuggerOwner?.VisibleWatches;
            if (!ReferenceEquals(OwnedDebugWatches.ItemsSource, rows))
            {
                OwnedDebugWatches.ItemsSource = rows;
            }
            var selected = _debuggerOwner?.SelectedWatch;
            if (!ReferenceEquals(OwnedDebugWatches.SelectedItem, selected))
            {
                OwnedDebugWatches.SelectedItem = selected;
            }
        }
        finally
        {
            _bindingOwnedWatches = false;
        }
    }

    private void OnOwnedWatchSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_bindingOwnedWatches && _debuggerOwner is { IsWatchPaneOpen: true } owner &&
            ReferenceEquals(e.Source, OwnedDebugWatches) && ReferenceEquals(OwnedDebugWatches.ItemsSource, owner.VisibleWatches))
        {
            owner.SelectedWatch = OwnedDebugWatches.SelectedItem as OwnedScriptDebuggerViewModel.WatchRow;
        }
    }

    private void ConfigureOwnedWatches()
    {
        OwnedWatchCompletion.Configure(OwnedDebugWatchExpression, () => _debuggerOwner?.CaptureWatchCompletion());
        OwnedDebugWatchExpression.AddHandler(KeyDownEvent, OnWatchExpressionKeyDown, RoutingStrategies.Tunnel);
        OwnedDebugWatches.AddHandler(KeyDownEvent, OnWatchGridKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnOwnedWatchFilterKeyDown, RoutingStrategies.Tunnel);
        ConfigureWatchRowMenu(OwnedDebugWatches, locals: false);
        ConfigureWatchRowMenu(OwnedDebugLocals, locals: true);
    }

    private void OnShowLocalsClick(object? sender, RoutedEventArgs e)
    {
        if (_debuggerOwner is { } owner)
        {
            owner.IsWatchPaneOpen = false;
        }
    }

    private void OnShowWatchClick(object? sender, RoutedEventArgs e)
    {
        if (_debuggerOwner is { } owner)
        {
            owner.IsWatchPaneOpen = true;
            OwnedDebugWatchExpression.Focus(NavigationMethod.Tab);
        }
    }

    private void OnAddWatchClick(object? sender, RoutedEventArgs e) => SubmitWatchInput();
    private void OnCancelWatchEditClick(object? sender, RoutedEventArgs e) => CancelWatchEdit();
    private void OnPinWatchClick(object? sender, RoutedEventArgs e) => _debuggerOwner?.ToggleWatchPin();
    private void OnRemoveWatchClick(object? sender, RoutedEventArgs e) => _debuggerOwner?.RemoveSelectedWatch();

    private void OnWatchFilterToggleClick(object? sender, RoutedEventArgs e)
    {
        if (_debuggerOwner is { IsWatchFilterOpen: true })
        {
            FocusWatchFilter();
        }
    }

    private void OnOwnedWatchFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _debuggerOwner is not { IsWatchPaneOpen: true, IsEditingWatch: false } owner)
        {
            return;
        }

        if (e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta &&
            (OwnedDebugWatchPane.IsKeyboardFocusWithin || OwnedDebugWatchTools.IsKeyboardFocusWithin))
        {
            owner.IsWatchFilterOpen = true;
            e.Handled = FocusWatchFilter();
        }
        else if (OwnedDebugWatchFilterInput.IsFocused && e.KeyModifiers == KeyModifiers.None)
        {
            if (e.Key == Key.Escape)
            {
                if (owner.WatchFilterText.Length > 0)
                {
                    owner.WatchFilterText = string.Empty;
                }
                else
                {
                    owner.IsWatchFilterOpen = false;
                    OwnedDebugWatchFilterToggle.Focus(NavigationMethod.Tab);
                }
                e.Handled = true;
            }
            else if (e.Key == Key.Down &&
                (owner.SelectedWatch ?? owner.VisibleWatches.FirstOrDefault()) is { } selected &&
                OwnedDebugWatches.Focus(NavigationMethod.Tab))
            {
                owner.SelectedWatch = selected;
                OwnedDebugWatches.ScrollIntoView(selected, column: null);
                e.Handled = true;
            }
        }
    }

    private bool FocusWatchFilter()
    {
        if (!OwnedDebugWatchFilterInput.Focus(NavigationMethod.Tab))
        {
            return false;
        }
        OwnedDebugWatchFilterInput.SelectAll();
        return true;
    }

    private async void OnEvaluateAllWatchesClick(object? sender, RoutedEventArgs e)
    {
        if (_debuggerOwner is { } owner)
        {
            await owner.EvaluateAllWatchesAsync();
        }
    }

    private async void OnEvaluateWatchClick(object? sender, RoutedEventArgs e)
    {
        if (_debuggerOwner is { } owner)
        {
            if (owner.CanInterruptWatch)
            {
                await owner.InterruptWatchAsync();
            }
            else
            {
                await owner.EvaluateWatchAsync();
            }
        }
    }

    private async void OnWatchExpressionKeyDown(object? sender, KeyEventArgs e)
    {
        if (await OwnedWatchCompletion.HandleKeyAsync(e)) return;
        if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.None })
        {
            e.Handled = true;
            SubmitWatchInput();
        }
        else if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None } && _debuggerOwner is { IsEditingWatch: true })
        {
            e.Handled = true;
            CancelWatchEdit();
        }
    }

    private void SubmitWatchInput()
    {
        if (_debuggerOwner is { } owner)
        {
            var editing = owner.IsEditingWatch;
            owner.SubmitWatchInput();
            if (editing && !owner.IsEditingWatch)
            {
                OwnedDebugWatches.Focus(NavigationMethod.Tab);
            }
        }
    }

    private void CancelWatchEdit()
    {
        _debuggerOwner?.CancelWatchEdit();
        OwnedDebugWatches.Focus(NavigationMethod.Tab);
    }

    private void StartWatchEdit()
    {
        if (_debuggerOwner?.BeginWatchEdit() == true)
        {
            OwnedDebugWatchExpression.Focus(NavigationMethod.Tab);
            OwnedDebugWatchExpression.SelectAll();
        }
    }

    private async void OnWatchGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (_debuggerOwner is not { IsWatchPaneOpen: true, SelectedWatch: { } row } owner ||
            !ReferenceEquals(row, OwnedDebugWatches.SelectedItem))
        {
            return;
        }

        if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.None } && OwnedDebugWatches.IsKeyboardFocusWithin &&
            GetWatchValuePresentation(FocusManager?.GetFocusedElement() as Control ?? OwnedDebugWatches) is { } presentation)
        {
            e.Handled = ShowOwnedWatchValue(presentation);
        }
        else if (e is { Key: Key.F2, KeyModifiers: KeyModifiers.None })
        {
            e.Handled = true;
            StartWatchEdit();
        }
        else if (e is { Key: Key.Delete, KeyModifiers: KeyModifiers.None } && !owner.IsEditingWatch)
        {
            e.Handled = true;
            owner.RemoveSelectedWatch();
        }
        else if (e.Key == Key.C && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && Clipboard is { } clipboard)
        {
            e.Handled = true;
            await clipboard.SetTextAsync(row.Value);
        }
    }

    private void ConfigureWatchRowMenu(DataGrid grid, bool locals)
    {
        grid.AddHandler(KeyUpEvent, (_, e) =>
        {
            if (grid.IsKeyboardFocusWithin && (e is { Key: Key.F10, KeyModifiers: KeyModifiers.Shift } or
                { Key: Key.Apps, KeyModifiers: KeyModifiers.None }))
            {
                e.Handled = ShowMenu(SelectedRow(), pointer: false);
            }
        }, RoutingStrategies.Tunnel);
        grid.AddHandler(ContextRequestedEvent, (sender, e) =>
        {
            var pointer = e.TryGetPosition(grid, out _);
            var row = pointer ? e.Source as DataGridRow ?? (e.Source as Visual)?.FindAncestorOfType<DataGridRow>() : SelectedRow();
            e.Handled = ShowMenu(row, pointer);
        }, RoutingStrategies.Tunnel);

        DataGridRow? SelectedRow() => grid.SelectedItem is { } selected ? grid.GetVisualDescendants()
            .OfType<DataGridRow>().FirstOrDefault(row => ReferenceEquals(row.DataContext, selected)) : null;

        bool ShowMenu(DataGridRow? row, bool pointer)
        {
            if (_debuggerOwner is not { } owner || !grid.IsEffectivelyVisible || grid.ContextMenu is not null ||
                row?.DataContext is not { } item || !ReferenceEquals(row.FindAncestorOfType<DataGrid>(), grid))
            {
                return false;
            }

            grid.SelectedItem = item;
            var capture = locals ? owner.GetLocalCapture() : null;
            if (locals && (capture is not { } local || !ReferenceEquals(local.Local, item) || !owner.CanWatchLocal(local)) ||
                !locals && !ReferenceEquals(owner.SelectedWatch, item))
            {
                return false;
            }

            var menu = new ContextMenu { Placement = pointer ? PlacementMode.Pointer : PlacementMode.Bottom, PlacementTarget = row };
            if (capture is { } target)
            {
                AddAction("Add to Watch", () => WatchLocal(pin: false));
                AddAction("Pin in Watch", () => WatchLocal(pin: true));

                void WatchLocal(bool pin)
                {
                    if (owner.WatchLocal(target, pin) is { } watch)
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (ReferenceEquals(_debuggerOwner, owner) && owner.IsWatchPaneOpen &&
                                ReferenceEquals(owner.SelectedWatch, watch) && OwnedDebugWatches.IsEffectivelyVisible)
                            {
                                OwnedDebugWatches.Focus(NavigationMethod.Tab);
                            }
                        }, DispatcherPriority.Loaded);
                    }
                }
            }
            else
            {
                if (GetWatchValuePresentation(OwnedDebugWatches) is { } presentation)
                {
                    var menuOrigin = FocusManager?.GetFocusedElement();
                    AddAction("View Captured Value", () => Dispatcher.UIThread.Post(() =>
                    {
                        var focus = FocusManager?.GetFocusedElement();
                        if (grid.ContextMenu is null && (focus is null or TopLevel || grid.IsKeyboardFocusWithin ||
                            ReferenceEquals(focus, menuOrigin)))
                        {
                            ShowOwnedWatchValue(presentation);
                        }
                    }, DispatcherPriority.Background));
                }
                if (item is OwnedScriptDebuggerViewModel.WatchRow { History.HasCaptures: true } historyRow)
                {
                    var expression = historyRow.Expression;
                    AddAction("Value History...", () => Dispatcher.UIThread.Post(async () =>
                    {
                        if (!IsVisible || grid.ContextMenu is not null || !grid.IsEffectivelyVisible ||
                            !ReferenceEquals(_debuggerOwner, owner) || !ReferenceEquals(owner.SelectedWatch, historyRow) ||
                            !ReferenceEquals(grid.SelectedItem, historyRow) || owner.IsEditingWatch || historyRow.Expression != expression ||
                            historyRow.History.Capture(expression) is not { } history) return;
                        await new DebuggerWatchHistoryWindow(history).ShowDialog(this);
                        if (IsVisible && ReferenceEquals(_debuggerOwner, owner) && ReferenceEquals(owner.SelectedWatch, historyRow) &&
                            grid.IsEffectivelyVisible) grid.Focus(NavigationMethod.Tab);
                    }, DispatcherPriority.Background));
                }
                AddAction("Edit Expression (F2)", () => Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(_debuggerOwner, owner) && owner.IsWatchPaneOpen && ReferenceEquals(owner.SelectedWatch, item))
                    {
                        StartWatchEdit();
                    }
                }, DispatcherPriority.Loaded));
                if (item is ViewModels.OwnedScriptDebuggerViewModel.WatchRow watch && owner.CanSetWatchEnabled(watch))
                {
                    var expression = watch.Expression;
                    var enable = !watch.IsEnabled;
                    AddAction(enable ? "Enable Watch" : "Disable Watch", () =>
                    {
                        if (watch.Expression == expression)
                        {
                            owner.SetWatchEnabled(watch, enable);
                        }
                    });
                }
            }

            row.DetachedFromVisualTree += Retire;
            row.DataContextChanged += Retire;
            menu.Closed += (_, _) =>
            {
                row.DetachedFromVisualTree -= Retire;
                row.DataContextChanged -= Retire;
                grid.ClearValue(ContextMenuProperty);
            };
            grid.ContextMenu = menu;
            menu.Open(grid);
            return true;

            void Retire(object? sender, EventArgs e) => menu.Close();

            void AddAction(string header, Action action)
            {
                var entry = new MenuItem { Header = header };
                entry.Click += (_, _) =>
                {
                    if (menu.IsOpen && IsVisible && grid.IsEffectivelyVisible && ReferenceEquals(_debuggerOwner, owner) &&
                        ReferenceEquals(row.DataContext, item) && ReferenceEquals(grid.SelectedItem, item))
                    {
                        action();
                    }
                };
                menu.Items.Add(entry);
            }
        }
    }
}
