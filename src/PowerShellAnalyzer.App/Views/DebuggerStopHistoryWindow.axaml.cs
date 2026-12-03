using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class DebuggerStopHistoryWindow : Window
{
    private DebuggerStopHistoryViewModel? _history;
    private bool _syncingFramePicker;
    private bool _syncingStopList;
    private CancellationTokenSource? _navigation;

    public DebuggerStopHistoryWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => BindHistory(DataContext as DebuggerStopHistoryViewModel);
        Closed += (_, _) => BindHistory(null);
        StopHistoryList.SelectionChanged += (_, _) =>
        {
            if (!_syncingStopList && _history is { } history &&
                StopHistoryList.SelectedItem is DebuggerStopArchive.RecordedStop stop)
                history.SelectedStop = stop;
        };
        StopHistoryFramePicker.SelectionChanged += (_, _) =>
        {
            if (!_syncingFramePicker && _history is { } history &&
                StopHistoryFramePicker.SelectedItem is DebuggerStopArchive.RecordedFrame frame)
                history.SelectedFrame = frame;
        };
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible) return;
            if (_history?.ShowBreakpointHits == true) StopHistoryBreakpointHits.Focus(NavigationMethod.Tab);
            else if (_history?.IsSingleSnapshot == true)
            {
                if (StopHistoryLocals.ItemsSource is { } && _history.SelectedFrame?.Locals.Count > 0)
                    StopHistoryLocals.Focus(NavigationMethod.Tab);
                else StopHistoryClose.Focus(NavigationMethod.Tab);
            }
            else FocusSelectedStop();
        }, DispatcherPriority.Loaded);
        StopHistoryLocals.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.None })
                e.Handled = TryOpenRecordedMembers();
        }, RoutingStrategies.Tunnel);
        StopHistoryComparison.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.None }) e.Handled = TryCompareMembers();
        }, RoutingStrategies.Tunnel);
        StopHistoryMembers.AddHandler(KeyDownEvent, CopyRecordedMember, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None })
            {
                e.Handled = true;
                if (StopHistoryFramePicker.IsDropDownOpen)
                    StopHistoryFramePicker.IsDropDownOpen = false;
                else if (StopHistoryRuns.IsDropDownOpen)
                    StopHistoryRuns.IsDropDownOpen = false;
                else if (!TryCloseRecordedMembers() && !TryCloseMemberDifferences())
                    Close();
            }
        }, RoutingStrategies.Tunnel);
    }

    private void OnViewMembersClick(object? sender, RoutedEventArgs e) => TryOpenRecordedMembers();
    private void OnBackToLocalsClick(object? sender, RoutedEventArgs e) => TryCloseRecordedMembers();
    private void OnCompareMembersClick(object? sender, RoutedEventArgs e) => TryCompareMembers();
    private void OnBackToComparisonClick(object? sender, RoutedEventArgs e) => TryCloseMemberDifferences();

    private bool TryCompareMembers()
    {
        if (_history is not { } history || !history.OpenMemberDifferences()) return false;
        FocusComparison(history, history.ComparisonRows.FirstOrDefault(), viewingMembers: true);
        return true;
    }

    private bool TryCloseMemberDifferences()
    {
        if (_history is not { } history || history.CloseMemberDifferences() is not { } row) return false;
        FocusComparison(history, row, viewingMembers: false);
        return true;
    }

    private void FocusComparison(DebuggerStopHistoryViewModel history, DebuggerStopComparison.ComparedLocal? row, bool viewingMembers)
    {
        var frame = history.SelectedFrame;
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible || !ReferenceEquals(_history, history) || !ReferenceEquals(history.SelectedFrame, frame) ||
                !history.ShowComparison || history.ShowMemberDifferences != viewingMembers) return;
            if (row is not null && history.ComparisonRows.Any(item => ReferenceEquals(item, row)))
            {
                StopHistoryComparison.SelectedItem = row;
                StopHistoryComparison.ScrollIntoView(row, null);
                StopHistoryComparison.Focus(NavigationMethod.Tab);
            }
            else if (viewingMembers) StopHistoryBackToComparison.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    private bool TryOpenRecordedMembers()
    {
        if (_history is not { } history || !history.OpenMembers()) return false;
        var structure = history.ViewedStructure;
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible || !ReferenceEquals(_history, history) || !ReferenceEquals(history.ViewedStructure, structure)) return;
            if (structure?.Members.FirstOrDefault() is { } first)
            {
                StopHistoryMembers.SelectedItem = first;
                (StopHistoryMembers.ContainerFromIndex(0) ?? StopHistoryMembers).Focus(NavigationMethod.Tab);
            }
            else StopHistoryBackToLocals.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
        return true;
    }

    private bool TryCloseRecordedMembers()
    {
        if (_history is not { } history || !history.CloseMembers()) return false;
        var frame = history.SelectedFrame;
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible && ReferenceEquals(_history, history) && ReferenceEquals(history.SelectedFrame, frame) &&
                history.ShowLocals && !history.ShowMembers)
                StopHistoryLocals.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
        return true;
    }

    private async void CopyRecordedMember(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.C || e.KeyModifiers is not (KeyModifiers.Control or KeyModifiers.Meta) ||
            _history?.ShowMembers != true || !StopHistoryMembers.IsKeyboardFocusWithin ||
            StopHistoryMembers.SelectedItem is not DebugCapturedLocalMember member || Clipboard is not { } clipboard)
            return;

        e.Handled = true;
        await clipboard.SetTextAsync(member.Value);
    }

    private void BindHistory(DebuggerStopHistoryViewModel? history)
    {
        _navigation?.Cancel();
        if (_history is not null) _history.PropertyChanged -= OnHistoryChanged;
        _history = history;
        if (_history is not null) _history.PropertyChanged += OnHistoryChanged;
        SyncStopList();
        SyncFramePicker();
    }

    private void OnHistoryChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(DebuggerStopHistoryViewModel.SelectedFrame) or nameof(DebuggerStopHistoryViewModel.SelectedStop))
            _navigation?.Cancel();
        if (args.PropertyName is nameof(DebuggerStopHistoryViewModel.VisibleStops) or nameof(DebuggerStopHistoryViewModel.SelectedStop))
            SyncStopList();
        if (args.PropertyName is nameof(DebuggerStopHistoryViewModel.Frames) or nameof(DebuggerStopHistoryViewModel.SelectedFrame))
            SyncFramePicker();
    }

    private async void OnGoToSourceClick(object? sender, RoutedEventArgs e)
    {
        if (_history is not { CanJumpToSource: true, SelectedStop: { } stop, SelectedFrame: { JumpTarget: { } source } frame,
            Navigate: { } navigate } history) return;

        using var request = new CancellationTokenSource();
        _navigation = request;
        history.IsNavigating = true;
        history.SetNavigationStatus("Checking recorded source...");
        try
        {
            var target = await navigate(source, IsCurrent, request.Token);
            if (!IsCurrent()) return;
            if (target is not null) Close(target);
            else history.SetNavigationStatus("Source changed or is unavailable. The captured excerpt is unchanged.");
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (IsCurrent()) history.SetNavigationStatus("The matching source could not be read.");
        }
        finally
        {
            _navigation = null;
            history.IsNavigating = false;
        }

        bool IsCurrent() => IsVisible && !request.IsCancellationRequested && ReferenceEquals(_history, history) &&
            ReferenceEquals(history.SelectedStop, stop) && ReferenceEquals(history.SelectedFrame, frame);
    }

    private void SyncFramePicker()
    {
        _syncingFramePicker = true;
        try
        {
            // Update the item list and selection together; a list swap clears Avalonia's prior selection.
            if (!ReferenceEquals(StopHistoryFramePicker.ItemsSource, _history?.Frames))
                StopHistoryFramePicker.ItemsSource = _history?.Frames;
            StopHistoryFramePicker.SelectedItem = _history?.SelectedFrame;
        }
        finally { _syncingFramePicker = false; }
    }

    private void SyncStopList()
    {
        _syncingStopList = true;
        try
        {
            if (!ReferenceEquals(StopHistoryList.ItemsSource, _history?.VisibleStops))
                StopHistoryList.ItemsSource = _history?.VisibleStops;
            StopHistoryList.SelectedItem = _history?.SelectedStop;
        }
        finally { _syncingStopList = false; }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    private void OnSetBaselineClick(object? sender, RoutedEventArgs e)
    {
        (DataContext as DebuggerStopHistoryViewModel)?.SetBaseline();
        FocusSelectedStop();
    }

    private void OnClearBaselineClick(object? sender, RoutedEventArgs e)
    {
        (DataContext as DebuggerStopHistoryViewModel)?.ClearBaseline();
        FocusSelectedStop();
    }

    private void FocusSelectedStop()
    {
        if (!IsVisible || StopHistoryList.IsKeyboardFocusWithin) return;
        var target = StopHistoryList.SelectedItem is { } selected
            ? StopHistoryList.ContainerFromItem(selected) ?? StopHistoryList : StopHistoryList;
        target.Focus(NavigationMethod.Tab);
    }
}
