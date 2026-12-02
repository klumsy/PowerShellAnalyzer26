using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DebuggerStopHistoryWindow : Window
{
    private DebuggerStopHistoryViewModel? _history;
    private bool _syncingFramePicker;
    private CancellationTokenSource? _navigation;

    public DebuggerStopHistoryWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => BindHistory(DataContext as DebuggerStopHistoryViewModel);
        Closed += (_, _) => BindHistory(null);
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
            else FocusSelectedStop();
        }, DispatcherPriority.Loaded);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None })
            {
                e.Handled = true;
                if (StopHistoryFramePicker.IsDropDownOpen)
                    StopHistoryFramePicker.IsDropDownOpen = false;
                else
                    Close();
            }
        }, RoutingStrategies.Tunnel);
    }

    private void BindHistory(DebuggerStopHistoryViewModel? history)
    {
        _navigation?.Cancel();
        if (_history is not null) _history.PropertyChanged -= OnHistoryChanged;
        _history = history;
        if (_history is not null) _history.PropertyChanged += OnHistoryChanged;
        SyncFramePicker();
    }

    private void OnHistoryChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(DebuggerStopHistoryViewModel.SelectedFrame) or nameof(DebuggerStopHistoryViewModel.SelectedStop))
            _navigation?.Cancel();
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
