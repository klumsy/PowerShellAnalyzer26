using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class DebuggerToolView : UserControl
{
    private async void OnBreakpointHitsClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow window) await window.ShowDebuggerStopHistoryAsync(showActiveBreakpointHits: true);
    }

    private async void OnCancelWatchEvaluationClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel owner)
        {
            await owner.InterruptPausedWatchAsync();
        }
    }

    private const double FullLocalsGridWidth = 280;
    private const double WideWatchGridWidth = 560;
    private MainWindowViewModel? _owner;
    private RunspaceTabViewModel? _watchRunspace;
    private (RunspaceTabViewModel Runspace, DebugStopInfo Stop, DebuggerCallStackFrameViewModel? Frame)? _callStackMenuSnapshot;
    private MenuFlyout? _openWatchActions;

    public DebuggerToolView()
    {
        InitializeComponent();
        DebuggerWatchCompletion.Configure(WatchExpressionInputBox, () => (DataContext as MainWindowViewModel)?.CaptureWatchCompletion());
        WatchExpressionInputBox.AddHandler(KeyDownEvent, OnWatchExpressionInputKeyDown, RoutingStrategies.Tunnel);
        CallStackList.AddHandler(KeyDownEvent, OnCopyDebuggerDetailsKeyDown, RoutingStrategies.Tunnel);
        DebuggerLocalsList.AddHandler(KeyDownEvent, OnCopyDebuggerDetailsKeyDown, RoutingStrategies.Tunnel);
        WatchList.AddHandler(KeyDownEvent, OnCopyWatchKeyDown, RoutingStrategies.Tunnel);
        PinnedWatchList.AddHandler(KeyDownEvent, OnCopyWatchKeyDown, RoutingStrategies.Tunnel);
        ConfigureWatchValue();
        ConfigureLocalValue();
        CallStackActionsButton.PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty && !CallStackActionsButton.IsVisible ||
                change.Property == IsEnabledProperty && !CallStackActionsButton.IsEnabled)
            {
                CallStackActionsButton.Flyout?.Hide();
            }
        };
        DataContextChanged += (_, _) =>
        {
            if (this.IsAttachedToVisualTree())
            {
                TrackOwner(DataContext as MainWindowViewModel);
            }
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        TrackOwner(DataContext as MainWindowViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        TrackOwner(null);
        base.OnDetachedFromVisualTree(e);
    }

    private void TrackOwner(MainWindowViewModel? owner)
    {
        _retireLocalEdit?.Invoke();
        CallStackActionsButton.Flyout?.Hide();
        _openWatchActions?.Hide();
        if (_owner is not null)
        {
            _owner.WatchEditRequested -= OnWatchEditRequested;
            _owner.PropertyChanged -= OnOwnerPropertyChanged;
        }

        _owner = owner;
        if (_owner is not null)
        {
            _owner.WatchEditRequested += OnWatchEditRequested;
            _owner.PropertyChanged += OnOwnerPropertyChanged;
        }
        TrackWatchRunspace();
    }

    private void OnOwnerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.SelectedRunspace))
        {
            CallStackActionsButton.Flyout?.Hide();
            _openWatchActions?.Hide();
            TrackWatchRunspace();
        }
    }

    private void TrackWatchRunspace()
    {
        _watchValueFlyout.Hide();
        _localValueFlyout.Hide();
        if (_watchRunspace is not null)
        {
            _watchRunspace.PinnedWatchEntries.CollectionChanged -= OnPinnedWatchEntriesChanged;
            _watchRunspace.PropertyChanged -= OnWatchRunspacePropertyChanged;
        }
        _watchRunspace = _owner?.SelectedRunspace;
        if (_watchRunspace is not null)
        {
            _watchRunspace.PinnedWatchEntries.CollectionChanged += OnPinnedWatchEntriesChanged;
            _watchRunspace.PropertyChanged += OnWatchRunspacePropertyChanged;
        }
        Dispatcher.UIThread.Post(RestoreWatchSelection, DispatcherPriority.Loaded);
        Dispatcher.UIThread.Post(RestoreCallStackSelection, DispatcherPriority.Loaded);
        Dispatcher.UIThread.Post(RestoreDebuggerLocalSelection, DispatcherPriority.Loaded);
    }

    private void OnPinnedWatchEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        Dispatcher.UIThread.Post(RestoreWatchSelection, DispatcherPriority.Loaded);

    private void OnWatchRunspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not RunspaceTabViewModel runspace || !ReferenceEquals(runspace, _watchRunspace))
        {
            return;
        }

        SyncLocalValue();

        if (e.PropertyName == nameof(RunspaceTabViewModel.WatchContextVersion) ||
            e.PropertyName == nameof(RunspaceTabViewModel.IsDebuggerWatchExpanded) && !runspace.IsDebuggerWatchExpanded ||
            e.PropertyName == nameof(RunspaceTabViewModel.IsDebuggerPinnedWatchesExpanded) && !runspace.IsDebuggerPinnedWatchesExpanded)
        {
            _openWatchActions?.Hide();
        }
        else if (e.PropertyName == nameof(RunspaceTabViewModel.DebuggerLocalsSummary))
        {
            Dispatcher.UIThread.Post(RestoreDebuggerLocalSelection, DispatcherPriority.Loaded);
        }
        else if (e.PropertyName == nameof(RunspaceTabViewModel.VisibleWatchEntries))
        {
            if (_watchMenuTarget is { Button.Name: "WatchRowActionsButton" } opened &&
                !runspace.VisibleWatchEntries.Contains(opened.Entry))
            {
                _openWatchActions?.Hide();
            }
            if (_watchValue is { } value && ReferenceEquals(value.List, WatchList))
            {
                _watchValueFlyout.Hide();
            }
            Dispatcher.UIThread.Post(RestoreWatchSelection, DispatcherPriority.Loaded);
        }

        if (e.PropertyName is nameof(RunspaceTabViewModel.WatchContextVersion) or
            nameof(RunspaceTabViewModel.IsWatchResumePending) or nameof(RunspaceTabViewModel.SelectedWatchEntry) or
            nameof(RunspaceTabViewModel.IsDebuggerWatchExpanded) or nameof(RunspaceTabViewModel.IsDebuggerPinnedWatchesExpanded))
        {
            ValidateWatchValue();
        }
    }

    internal bool RevealPinnedWatch(RunspaceTabViewModel runspace, DebuggerWatchEntryViewModel entry, Func<bool> canReveal)
    {
        if (!IsEffectivelyVisible || !ReferenceEquals(_owner?.SelectedRunspace, runspace) || !canReveal() ||
            !ReferenceEquals(PinnedWatchList.ItemsSource, runspace.PinnedWatchEntries) ||
            runspace.PinnedWatchEntries.IndexOf(entry) is not (>= 0 and var index))
        {
            return false;
        }

        runspace.IsDebuggerPinnedWatchesExpanded = true;
        if (!PinnedWatchList.IsEffectivelyVisible)
        {
            return false;
        }
        PinnedWatchList.ScrollIntoView(index);
        // Realizing a virtualized row can run layout before this call returns.
        if (!canReveal() || PinnedWatchList.ContainerFromIndex(index) is not ListBoxItem row ||
            !ReferenceEquals(row.DataContext, entry))
        {
            return false;
        }

        // Scrolling is navigation only. Selecting a watch also changes the inspected object.
        row.BringIntoView();
        return true;
    }

    internal bool RevealWatch(RunspaceTabViewModel runspace, DebuggerWatchEntryViewModel entry, Func<bool> canReveal)
    {
        if (!IsEffectivelyVisible || !ReferenceEquals(_owner?.SelectedRunspace, runspace) ||
            !canReveal() || !runspace.WatchEntries.Contains(entry))
        {
            return false;
        }

        runspace.IsDebuggerWatchExpanded = true;
        if (!runspace.VisibleWatchEntries.Contains(entry))
        {
            // An explicit Go to Watch should not end at a filtered-out row.
            runspace.WatchFilter = string.Empty;
        }
        if (!WatchList.IsEffectivelyVisible || !ReferenceEquals(WatchList.ItemsSource, runspace.VisibleWatchEntries))
        {
            return false;
        }
        WatchList.ScrollIntoView(entry, column: null);
        if (!canReveal() || WatchList.GetVisualDescendants().OfType<DataGridRow>().FirstOrDefault(row =>
            row.IsEffectivelyVisible && ReferenceEquals(row.DataContext, entry)) is not { } row)
        {
            return false;
        }

        row.BringIntoView();
        return true;
    }

    private void RestoreWatchSelection()
    {
        if (_owner?.SelectedRunspace is { } runspace &&
            ReferenceEquals(WatchList.ItemsSource, runspace.VisibleWatchEntries) &&
            ReferenceEquals(PinnedWatchList.ItemsSource, runspace.PinnedWatchEntries))
        {
            var selection = runspace.SelectedWatchEntry;
            WatchList.SetCurrentValue(DataGrid.SelectedItemProperty, runspace.SelectedVisibleWatchEntry);
            PinnedWatchList.SetCurrentValue(SelectingItemsControl.SelectedItemProperty,
                selection is { IsPinned: true } ? selection : null);
        }
    }

    private void OnWatchSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, WatchList) && _owner?.SelectedRunspace is { IsApplyingWatchFilter: false } runspace &&
            ReferenceEquals(WatchList.ItemsSource, runspace.VisibleWatchEntries) &&
            WatchList.SelectedItem is DebuggerWatchEntryViewModel entry && runspace.VisibleWatchEntries.Contains(entry))
        {
            runspace.SelectedWatchEntry = entry;
        }
    }

    private void OnPinnedWatchSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, PinnedWatchList) && _owner?.SelectedRunspace is { } runspace &&
            ReferenceEquals(PinnedWatchList.ItemsSource, runspace.PinnedWatchEntries) &&
            PinnedWatchList.SelectedItem is DebuggerWatchEntryViewModel entry && runspace.PinnedWatchEntries.Contains(entry))
        {
            runspace.SelectedWatchEntry = entry;
        }
    }

    private void RestoreCallStackSelection()
    {
        if (_owner?.SelectedRunspace is { } runspace &&
            ReferenceEquals(CallStackList.ItemsSource, runspace.VisibleCallStackFrames))
        {
            var frame = runspace.SelectedCallStackFrame;
            CallStackList.SetCurrentValue(SelectingItemsControl.SelectedItemProperty,
                frame is not null && runspace.VisibleCallStackFrames.Contains(frame) ? frame : null);
        }
    }

    private void RestoreDebuggerLocalSelection()
    {
        if (_owner?.SelectedRunspace is { } runspace &&
            ReferenceEquals(DebuggerLocalsList.ItemsSource, runspace.DebuggerLocalRows))
        {
            var local = runspace.SelectedDebuggerLocal;
            DebuggerLocalsList.SetCurrentValue(DataGrid.SelectedItemProperty,
                local is not null && runspace.DebuggerLocalRows.Contains(local) ? local : null);
        }
    }

    private void OnDebuggerLocalSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        // A collection reset is not an explicit choice of a local in the current frame.
        if (ReferenceEquals(e.Source, DebuggerLocalsList) &&
            _owner?.SelectedRunspace is { IsDebuggerStopped: true, IsApplyingDebuggerStop: false,
                IsWatchResumePending: false, IsApplyingDebuggerLocalProjection: false } runspace &&
            ReferenceEquals(DebuggerLocalsList.ItemsSource, runspace.DebuggerLocalRows) &&
            DebuggerLocalsList.SelectedItem is DebuggerVariableViewModel local && runspace.DebuggerLocalRows.Contains(local))
        {
            runspace.SelectedDebuggerLocal = local;
        }
    }

    private void OnCallStackSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        // A list reset during runspace rebinding is not a request to clear its stopped frame.
        if (ReferenceEquals(e.Source, CallStackList) &&
            _owner?.SelectedRunspace is { IsDebuggerStopped: true, IsApplyingDebuggerStop: false, IsWatchResumePending: false } runspace &&
            ReferenceEquals(CallStackList.ItemsSource, runspace.VisibleCallStackFrames) &&
            CallStackList.SelectedItem is DebuggerCallStackFrameViewModel frame && runspace.VisibleCallStackFrames.Contains(frame))
        {
            runspace.SelectedCallStackFrame = frame;
        }
    }

    private (RunspaceTabViewModel Runspace, DebugStopInfo Stop)? GetCopyableCallStack() =>
        _owner?.SelectedRunspace is { IsDebuggerStopped: true, IsApplyingDebuggerStop: false,
            IsWatchResumePending: false, CurrentDebuggerStop: { CallStack.Count: > 0 } stop } runspace
            ? (runspace, stop) : null;

    private void OnCallStackActionsOpening(object? sender, EventArgs e)
    {
        _callStackMenuSnapshot = GetCopyableCallStack() is { } current
            ? (current.Runspace, current.Stop, GetSelectedCopyableFrame(current.Runspace, current.Stop))
            : null;
        if (sender is MenuFlyout flyout && flyout.Items.OfType<MenuItem>()
                .FirstOrDefault(static item => item.Name == "CopyFrameDetailsAction") is { } copyFrame)
        {
            copyFrame.IsEnabled = _callStackMenuSnapshot?.Frame is not null;
        }
        if (_callStackMenuSnapshot is null && e is CancelEventArgs cancelEvent)
        {
            cancelEvent.Cancel = true;
        }
    }

    private void OnCallStackActionsClosed(object? sender, EventArgs e) => _callStackMenuSnapshot = null;

    private void OnToggleHostFramesClick(object? sender, RoutedEventArgs e) => _owner?.SelectedRunspace?.ToggleHostFrames();

    private void OnLocalsGridSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (sender is DataGrid grid && grid.Columns.FirstOrDefault(static column => column.Tag is "secondary") is { } type)
        {
            type.IsVisible = e.NewSize.Width >= FullLocalsGridWidth;
        }
    }

    private async void OnCopyCallStackClick(object? sender, RoutedEventArgs e)
    {
        if (!IsCurrentCallStackMenu() || _callStackMenuSnapshot is not { } opened ||
            TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return;
        }

        var stop = opened.Stop;
        await clipboard.SetTextAsync(string.Join(Environment.NewLine, stop.CallStack.Select(frame => FormatFrame(stop, frame))));
    }

    private static string FormatFrame(DebugStopInfo stop, DebugCallStackFrameInfo frame)
    {
        var (function, path, line, column) = GetFrameLocation(stop, frame);
        var location = string.IsNullOrEmpty(path) ? (line > 0 ? $"line {line}" : "source unavailable")
            : line <= 0 ? path
            : column <= 0 ? $"{path}:{line}" : $"{path}:{line}:{column}";
        return $"#{frame.Index} {function} at {location}";
    }

    private void OnWatchListSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (sender is not DataGrid grid)
        {
            return;
        }

        var isWide = e.NewSize.Width >= WideWatchGridWidth;
        if (grid.Classes.Contains("wide-watch") == isWide)
        {
            return;
        }

        grid.Classes.Set("wide-watch", isWide);
        // Only the secondary metadata columns move; the primary cells and selection stay in place.
        foreach (var column in grid.Columns.OfType<DataGridTextColumn>())
        {
            column.IsVisible = isWide;
        }
    }

    private void OnWatchRowActionsLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Flyout: MenuFlyout flyout })
        {
            // A recycled grid cell can be loaded more than once.
            flyout.Opening -= OnWatchActionsOpening;
            flyout.Opening += OnWatchActionsOpening;
            flyout.Closed -= OnWatchActionsClosed;
            flyout.Closed += OnWatchActionsClosed;
        }
    }

    private void OnWatchActionsOpening(object? sender, EventArgs e)
    {
        if (sender is not MenuFlyout flyout)
        {
            return;
        }

        if (flyout.Target is not Button { DataContext: DebuggerWatchEntryViewModel entry } button ||
            DataContext is not MainWindowViewModel { SelectedRunspace: { } runspace } viewModel ||
            !IsCurrentWatchList(button.Name == "PinnedWatchActionsButton" ? PinnedWatchList : WatchList, runspace, entry))
        {
            if (e is CancelEventArgs cancelEvent)
            {
                cancelEvent.Cancel = true;
            }

            return;
        }

        _openWatchActions = flyout;
        var capture = WatchClipboardCapture.From(entry);
        _watchMenuTarget = new(flyout, button, runspace, entry, runspace.WatchContextVersion, entry.WatchRequestVersion,
            entry.IsEnabled, capture);
        var pinnedIndex = runspace.PinnedWatchEntries.IndexOf(entry);
        // The presenter can already exist when Opening fires. Bind the recycled row's commands.
        foreach (var item in flyout.Items.OfType<MenuItem>())
        {
            item.CommandParameter = entry;
            item.Command = item.Name switch
            {
                "PinWatchAction" => viewModel.TogglePinWatchEntryCommand,
                "RefreshWatchAction" => viewModel.RefreshWatchEntryCommand,
                "EditWatchAction" => viewModel.EditWatchEntryCommand,
                "RemoveWatchAction" => viewModel.RemoveWatchEntryCommand,
                "MovePinnedWatchUpAction" => viewModel.MovePinnedWatchUpCommand,
                "MovePinnedWatchDownAction" => viewModel.MovePinnedWatchDownCommand,
                _ => null
            };
            item.IsEnabled = item.Name switch
            {
                "MovePinnedWatchUpAction" => pinnedIndex > 0,
                "MovePinnedWatchDownAction" => pinnedIndex >= 0 && pinnedIndex < runspace.PinnedWatchEntries.Count - 1,
                "RefreshWatchAction" => entry.IsEnabled,
                "CopyWatchValueAction" => capture.Value is not null,
                "ViewWatchValueAction" => capture.Value is not null || capture.Error is not null,
                "WatchHistoryAction" => entry.History.HasCaptures,
                _ => true
            };
            if (item.Name == "PinWatchAction")
            {
                item.Header = $"{entry.PinButtonText} Watch";
            }
            else if (item.Name == "CopyWatchValueAction")
            {
                item.Header = capture.IsStale && capture.Value is not null ? "Copy Last Value" : "Copy Value";
            }
            else if (item.Name == "ViewWatchValueAction")
            {
                item.Header = capture.Value is not null && capture.IsStale ? "View Last Value" :
                    capture.Error is not null ? "View Error" : "View Value";
            }
            else if (item.Name == "ToggleWatchEnabledAction")
            {
                item.Header = entry.IsEnabled ? "Disable Watch" : "Enable Watch";
            }
        }
    }

    private void OnWatchActionsClosed(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, _openWatchActions))
        {
            _openWatchActions = null;
            _watchMenuTarget = null;
        }
    }

    private void OnWatchEditRequested(RunspaceTabViewModel runspace, DebuggerWatchEntryViewModel entry, bool startingEdit)
    {
        if (ReferenceEquals(_owner?.SelectedRunspace, runspace) && ReferenceEquals(runspace.EditingWatchEntry, entry))
        {
            runspace.IsDebuggerWatchExpanded = true;
        }

        // Wait for the bindings and the flyout's return-focus behavior.
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(runspace.EditingWatchEntry, entry) &&
                ReferenceEquals(_owner?.SelectedRunspace, runspace) &&
                WatchExpressionInputBox.IsEffectivelyVisible)
            {
                WatchExpressionInputBox.BringIntoView();
                WatchExpressionInputBox.Focus();
                if (startingEdit && string.Equals(WatchExpressionInputBox.Text, entry.Expression, StringComparison.Ordinal))
                {
                    WatchExpressionInputBox.SelectAll();
                }
            }
        }, DispatcherPriority.Background);
    }

    private async void OnWatchExpressionInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (await DebuggerWatchCompletion.HandleKeyAsync(e)) return;
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            e.Handled = viewModel.CancelWatchEdit();
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (viewModel.EvaluateWatchExpressionCommand.CanExecute(null))
            {
                await viewModel.EvaluateWatchExpressionCommand.ExecuteAsync(null);
            }
        }
    }
}
