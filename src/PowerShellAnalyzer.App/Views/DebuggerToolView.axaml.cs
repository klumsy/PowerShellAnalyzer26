using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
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
    private const double FullLocalsGridWidth = 280;
    private const double WideWatchGridWidth = 560;
    private MainWindowViewModel? _owner;
    private (RunspaceTabViewModel Runspace, DebugStopInfo Stop, DebuggerCallStackFrameViewModel? Frame)? _callStackMenuSnapshot;

    public DebuggerToolView()
    {
        InitializeComponent();
        CallStackList.AddHandler(KeyDownEvent, OnCopyDebuggerDetailsKeyDown, RoutingStrategies.Tunnel);
        DebuggerLocalsList.AddHandler(KeyDownEvent, OnCopyDebuggerDetailsKeyDown, RoutingStrategies.Tunnel);
        ViewLocalValueButton.PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty && !ViewLocalValueButton.IsVisible ||
                change.Property == IsEnabledProperty && !ViewLocalValueButton.IsEnabled)
            {
                ViewLocalValueButton.Flyout?.Hide();
            }
        };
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
        CallStackActionsButton.Flyout?.Hide();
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
    }

    private void OnOwnerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.SelectedRunspace))
        {
            CallStackActionsButton.Flyout?.Hide();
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

    private void OnDebuggerLocalFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None &&
            sender is TextBox { Text.Length: > 0 } box)
        {
            box.Text = string.Empty;
            e.Handled = true;
        }
    }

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
        }
    }

    private void OnWatchActionsOpening(object? sender, EventArgs e)
    {
        if (sender is not MenuFlyout flyout)
        {
            return;
        }

        if (flyout.Target?.DataContext is not DebuggerWatchEntryViewModel entry ||
            DataContext is not MainWindowViewModel viewModel)
        {
            if (e is CancelEventArgs cancelEvent)
            {
                cancelEvent.Cancel = true;
            }

            return;
        }

        // The presenter can already exist when Opening fires. Keep its items and bind the recycled row's commands.
        foreach (var item in flyout.Items.OfType<MenuItem>())
        {
            item.CommandParameter = entry;
            item.Command = item.Name switch
            {
                "PinWatchAction" => viewModel.TogglePinWatchEntryCommand,
                "RefreshWatchAction" => viewModel.RefreshWatchEntryCommand,
                "EditWatchAction" => viewModel.EditWatchEntryCommand,
                "RemoveWatchAction" => viewModel.RemoveWatchEntryCommand,
                _ => null
            };
            if (item.Name == "PinWatchAction")
            {
                item.Header = $"{entry.PinButtonText} Watch";
            }
        }
    }

    private void OnWatchEditRequested(RunspaceTabViewModel runspace, DebuggerWatchEntryViewModel entry)
    {
        // Wait for the bindings and the flyout's return-focus behavior.
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(runspace.EditingWatchEntry, entry) &&
                ReferenceEquals(_owner?.SelectedRunspace, runspace) &&
                WatchExpressionInputBox.IsEffectivelyVisible)
            {
                WatchExpressionInputBox.BringIntoView();
                WatchExpressionInputBox.Focus();
                WatchExpressionInputBox.SelectAll();
            }
        }, DispatcherPriority.Background);
    }

    private async void OnWatchExpressionInputKeyDown(object? sender, KeyEventArgs e)
    {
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
