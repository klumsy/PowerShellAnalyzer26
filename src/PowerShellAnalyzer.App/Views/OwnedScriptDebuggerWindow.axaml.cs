using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class OwnedScriptDebuggerWindow : Window
{
    private bool _allowClose;
    private OwnedScriptDebuggerViewModel? _debuggerOwner;
    private bool _showingReview;
    private bool _reviewFocusPending;
    private int _reviewFocusRevision;

    public OwnedScriptDebuggerWindow()
    {
        InitializeComponent();
        ConfigureOwnedHostPrompt();
        ConfigureOwnedLocalValue();
        ConfigureOwnedWatchValue();
        ConfigureOwnedWatches();
        ConfigureOwnedCallStack();
        ConfigureOwnedImmediateCompletion();
        ConfigureOwnedImmediateSignature();
        DataContextChanged += (_, _) => SetDebuggerOwner(DataContext as OwnedScriptDebuggerViewModel);
        Closed += (_, _) => SetDebuggerOwner(null);
        Activated += (_, _) => RetryReviewFocus();
        AddHandler(KeyDownEvent, OnReviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnStopNavigationKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnExecutionControlKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnOwnedTraceKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnOwnedImmediateKeyDown, RoutingStrategies.Tunnel);
        OwnedDebugFrames.AddHandler(KeyDownEvent, OnCopyCapturedDetailsKeyDown, RoutingStrategies.Tunnel);
        OwnedDebugLocals.AddHandler(KeyDownEvent, OnCopyCapturedDetailsKeyDown, RoutingStrategies.Tunnel);
        OwnedDebugLocalsFilter.AddHandler(KeyDownEvent, OnLocalsFilterKeyDown, RoutingStrategies.Tunnel);
        TraceGridClipboard.Attach(OwnedDebugTraceHits, values: false, GetTraceProjection);
        TraceGridClipboard.Attach(OwnedDebugTraceValues, values: true, GetTraceProjection);
    }

    private TraceGridClipboard.Projection? GetTraceProjection() => DataContext is OwnedScriptDebuggerViewModel { IsTracePaneOpen: true } debugger
        ? new(debugger, debugger.VisibleTraceCaptures, debugger.SelectedTraceCapture) : null;

    private void SetDebuggerOwner(OwnedScriptDebuggerViewModel? debugger)
    {
        CloseCapturedLine(restoreFocus: false);
        if (_debuggerOwner is not null)
        {
            _debuggerOwner.PropertyChanged -= OnDebuggerStateChanged;
            _debuggerOwner.DismissImmediateCompletion();
        }
        DismissOwnedImmediateSignature();
        _reviewFocusRevision++;
        _debuggerOwner = debugger;
        _showingReview = false;
        _reviewFocusPending = false;
        if (debugger is not null)
        {
            debugger.PropertyChanged += OnDebuggerStateChanged;
        }
        OnDebuggerStateChanged(debugger, new PropertyChangedEventArgs(string.Empty));
    }

    private void OnDebuggerStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, _debuggerOwner))
        {
            return;
        }

        if (_capturedLineSource is { } source && !ReferenceEquals(source, _debuggerOwner?.SourceExcerpt))
        {
            CloseCapturedLine(restoreFocus: false);
        }

        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(OwnedScriptDebuggerViewModel.PendingHostPrompt))
        {
            SyncOwnedHostPrompt();
        }
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName is nameof(OwnedScriptDebuggerViewModel.VisibleTraceCaptures)
            or nameof(OwnedScriptDebuggerViewModel.SelectedTraceCapture))
        {
            BindOwnedTraceHits();
        }
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName is nameof(OwnedScriptDebuggerViewModel.VisibleWatches)
            or nameof(OwnedScriptDebuggerViewModel.SelectedWatch))
        {
            BindOwnedWatches();
        }

        SyncOwnedLocalValue();
        SyncOwnedWatchValue();
        SyncOwnedFrameMenu();
        FollowOwnedImmediateOutput();
        PresentOwnedImmediateCompletion();
        SyncOwnedImmediateSignature();
        if (_debuggerOwner is not { } debugger || debugger.IsReviewingConditions == _showingReview)
        {
            return;
        }

        var reviewing = _showingReview = _reviewFocusPending = debugger.IsReviewingConditions;
        QueueReviewFocus(debugger, reviewing);
    }

    private void RetryReviewFocus()
    {
        if (!_reviewFocusPending || _debuggerOwner is not { IsReviewingConditions: true } debugger)
        {
            return;
        }

        if (FocusManager?.GetFocusedElement() is Control { IsEffectivelyVisible: true } focused &&
            focused is not TopLevel && ReferenceEquals(TopLevel.GetTopLevel(focused), this))
        {
            _reviewFocusPending = false;
            return;
        }
        QueueReviewFocus(debugger, reviewing: true);
    }

    private void QueueReviewFocus(OwnedScriptDebuggerViewModel debugger, bool reviewing)
    {
        var revision = ++_reviewFocusRevision;
        var origin = FocusManager?.GetFocusedElement();
        Control target = reviewing ? OwnedDebugConditionPreview : OwnedDebugReviewConditions;
        Dispatcher.UIThread.Post(() =>
        {
            if (revision != _reviewFocusRevision || !IsVisible || !IsActive || !target.IsEffectivelyVisible ||
                !ReferenceEquals(DataContext, debugger) || (reviewing ? !debugger.IsReviewingConditions : !debugger.CanLaunch))
            {
                return;
            }

            _reviewFocusPending = false;
            var focused = FocusManager?.GetFocusedElement();
            if (ReferenceEquals(focused, origin) || focused is null or TopLevel || focused is Control { IsEffectivelyVisible: false })
            {
                target.Focus(NavigationMethod.Tab);
            }
        }, DispatcherPriority.Loaded);
    }

    private void OnReviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None } && _debuggerOwner is { IsReviewingConditions: true } debugger)
        {
            e.Handled = true;
            debugger.DecideConditionReview(false);
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (!_allowClose && e.CloseReason == WindowCloseReason.WindowClosing)
        {
            e.Cancel = true;
            Hide();
        }
    }

    internal void ClosePermanently()
    {
        _allowClose = true;
        Close();
    }

    private void OnLaunchClick(object? sender, RoutedEventArgs e) => (DataContext as OwnedScriptDebuggerViewModel)?.Launch();
    private void OnApproveConditionsClick(object? sender, RoutedEventArgs e) => (DataContext as OwnedScriptDebuggerViewModel)?.DecideConditionReview(true);
    private void OnCancelConditionsClick(object? sender, RoutedEventArgs e) => (DataContext as OwnedScriptDebuggerViewModel)?.DecideConditionReview(false);
    private void OnHideClick(object? sender, RoutedEventArgs e) => Hide();

    private void OnGoToExecutionClick(object? sender, RoutedEventArgs e) => GoToExecution();

    private void OnStopNavigationKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None } && OwnedDebugCapturedLinePanel.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            CloseCapturedLine(restoreFocus: true);
            return;
        }
        if (e is { Key: Key.G, KeyModifiers: KeyModifiers.Control } &&
            (OwnedDebugSource.IsKeyboardFocusWithin || OwnedDebugCapturedLinePanel.IsKeyboardFocusWithin) &&
            _debuggerOwner?.SourceExcerpt is { IsFullSource: true } source &&
            ReferenceEquals(OwnedDebugSource.Excerpt, source))
        {
            e.Handled = true;
            ShowCapturedLine(source);
            return;
        }
        if (e is { Key: Key.Home, KeyModifiers: KeyModifiers.Alt })
        {
            CloseCapturedLine(restoreFocus: false);
            e.Handled = GoToExecution();
        }
    }

    private bool GoToExecution()
    {
        if (DataContext is not OwnedScriptDebuggerViewModel debugger || debugger.GoToExecutionFrame() is not { } frame)
        {
            return false;
        }

        if (ReferenceEquals(DataContext, debugger) && frame.StopId == debugger.StopId &&
            ReferenceEquals(debugger.SelectedFrame, frame))
        {
            if (ReferenceEquals(OwnedDebugFrames.ItemsSource, debugger.Frames))
            {
                OwnedDebugFrames.ScrollIntoView(frame, column: null);
            }
            if (debugger.SourceExcerpt is { } source && ReferenceEquals(OwnedDebugSource.Excerpt, source) &&
                OwnedDebugSource.TextArea.Focus(NavigationMethod.Tab))
            {
                OwnedDebugSource.RevealMarkedLocation(moveCaret: true);
            }
            else
            {
                // Missing source must not lose the keyboard route back into the captured stack.
                OwnedDebugFrames.Focus(NavigationMethod.Tab);
            }
        }
        return true;
    }

    private void OnFrameSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, OwnedDebugFrames) || DataContext is not OwnedScriptDebuggerViewModel debugger ||
            !ReferenceEquals(OwnedDebugFrames.ItemsSource, debugger.Frames))
        {
            return;
        }

        if (OwnedDebugFrames.SelectedItem is OwnedScriptDebuggerViewModel.Frame frame)
        {
            debugger.SelectedFrame = frame;
        }
        else if (debugger.SelectedFrame is { } previous && e.RemovedItems.Contains(previous))
        {
            // A transient clear during a new stop belongs to the retired row, not the new selection.
            debugger.SelectedFrame = null;
        }
    }

    private void OnLocalSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, OwnedDebugLocals) && DataContext is OwnedScriptDebuggerViewModel debugger &&
            ReferenceEquals(OwnedDebugLocals.ItemsSource, debugger.VisibleLocals))
        {
            debugger.SelectVisibleLocal(OwnedDebugLocals.SelectedItem as OwnedScriptDebuggerViewModel.Local);
        }
    }

    private void OnLocalsFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None } &&
            DataContext is OwnedScriptDebuggerViewModel { LocalsFilter.Length: > 0 } debugger)
        {
            e.Handled = true;
            debugger.LocalsFilter = string.Empty;
        }
    }

    private async void OnCopyCapturedDetailsKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.C or Key.Insert) || e.KeyModifiers is not (KeyModifiers.Control or KeyModifiers.Meta) ||
            sender is not DataGrid { IsKeyboardFocusWithin: true, IsEffectivelyVisible: true } grid)
        {
            return;
        }

        e.Handled = true;
        if (DataContext is not OwnedScriptDebuggerViewModel debugger || Clipboard is not { } clipboard)
        {
            return;
        }

        var capture = grid.SelectedItem switch
        {
            OwnedScriptDebuggerViewModel.Frame frame when ReferenceEquals(grid, OwnedDebugFrames) &&
                ReferenceEquals(grid.ItemsSource, debugger.Frames) => debugger.CopyFrameDetails(frame),
            OwnedScriptDebuggerViewModel.Local local when ReferenceEquals(grid, OwnedDebugLocals) &&
                ReferenceEquals(grid.ItemsSource, debugger.VisibleLocals) => debugger.CopyLocalDetails(local),
            _ => null
        };
        if (capture is not null)
        {
            await clipboard.SetTextAsync(capture);
        }
    }

    private async void OnContinueClick(object? sender, RoutedEventArgs e) => await ResumeAsync(DebugResumeActionKind.Continue);
    private async void OnPauseClick(object? sender, RoutedEventArgs e) =>
        await ((DataContext as OwnedScriptDebuggerViewModel)?.PauseAsync() ?? Task.CompletedTask);
    private async void OnStepIntoClick(object? sender, RoutedEventArgs e) => await ResumeAsync(DebugResumeActionKind.StepInto);
    private async void OnStepOverClick(object? sender, RoutedEventArgs e) => await ResumeAsync(DebugResumeActionKind.StepOver);
    private async void OnStepOutClick(object? sender, RoutedEventArgs e) => await ResumeAsync(DebugResumeActionKind.StepOut);
    private async void OnStopClick(object? sender, RoutedEventArgs e) =>
        await ((DataContext as OwnedScriptDebuggerViewModel)?.StopAsync() ?? Task.CompletedTask);

    private async void OnRestartClick(object? sender, RoutedEventArgs e) =>
        await ((DataContext as OwnedScriptDebuggerViewModel)?.RestartAsync() ?? Task.CompletedTask);

    private async void OnRunToCursorClick(object? sender, RoutedEventArgs e) => await RunToCapturedCursorAsync();

    private async void OnToggleCapturedSourceClick(object? sender, RoutedEventArgs e)
    {
        if (_debuggerOwner is not { CanToggleCapturedSource: true } owner)
        {
            return;
        }

        var previous = OwnedDebugSource.Excerpt;
        var caret = OwnedDebugSource.GetCapturedCaretPosition();
        OwnedDebugSource.TextArea.Caret.PositionChanged += TrackCaret;
        OwnedSourceExcerpt? source;
        try
        {
            source = await owner.ToggleCapturedSourceAsync();
        }
        finally
        {
            OwnedDebugSource.TextArea.Caret.PositionChanged -= TrackCaret;
        }
        if (source is null || !IsVisible ||
            !ReferenceEquals(_debuggerOwner, owner) || !ReferenceEquals(OwnedDebugSource.Excerpt, source))
        {
            return;
        }

        var focus = FocusManager?.GetFocusedElement();
        if (ReferenceEquals(focus, OwnedDebugSourceToggle) || focus is null or TopLevel || OwnedDebugSource.IsKeyboardFocusWithin)
        {
            OwnedDebugSource.TextArea.Focus(NavigationMethod.Tab);
        }
        if (caret is { } position)
        {
            OwnedDebugSource.RestoreCapturedCaret(position);
        }

        void TrackCaret(object? sender, EventArgs args)
        {
            if (ReferenceEquals(OwnedDebugSource.Excerpt, previous))
            {
                caret = OwnedDebugSource.GetCapturedCaretPosition();
            }
        }
    }

    private Task RunToCapturedCursorAsync() => _debuggerOwner is { CanRunToCapturedCursor: true } owner &&
        OwnedDebugSource.Excerpt is { } excerpt && OwnedDebugSource.GetCapturedCaretPosition() is { } position
            ? owner.RunToCapturedCursorAsync(excerpt, position) : Task.CompletedTask;

    private async void OnExecutionControlKeyDown(object? sender, KeyEventArgs e)
    {
        if (!IsVisible || _debuggerOwner is not { IsReviewingConditions: false, PendingHostPrompt: null } debugger)
        {
            return;
        }

        if (e is { Key: Key.F5, KeyModifiers: KeyModifiers.None } && debugger.CanLaunch)
        {
            e.Handled = true;
            debugger.Launch();
            return;
        }

        if (e is { Key: Key.F5, KeyModifiers: KeyModifiers.Shift } && debugger.CanStop)
        {
            e.Handled = true;
            await debugger.StopAsync();
            return;
        }
        if (e is { Key: Key.F5, KeyModifiers: KeyModifiers.Shift } && debugger.CanCancelImmediate)
        {
            e.Handled = true;
            await debugger.CancelImmediateAsync();
            return;
        }
        if (e is { Key: Key.F5, KeyModifiers: KeyModifiers.Shift } && debugger.CanInterruptWatch)
        {
            e.Handled = true;
            await debugger.InterruptWatchAsync();
            return;
        }
        if (e.Key == Key.F5 &&
            e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or (KeyModifiers.Meta | KeyModifiers.Shift) &&
            debugger.CanRestart)
        {
            e.Handled = true;
            await debugger.RestartAsync();
            return;
        }

        if (e is { Key: Key.F10, KeyModifiers: KeyModifiers.Control } && OwnedDebugSource.TextArea.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            await RunToCapturedCursorAsync();
            return;
        }

        DebugResumeActionKind? action = (e.Key, e.KeyModifiers) switch
        {
            (Key.F5, KeyModifiers.None) => DebugResumeActionKind.Continue,
            (Key.F10, KeyModifiers.None) => DebugResumeActionKind.StepOver,
            (Key.F11, KeyModifiers.None) => DebugResumeActionKind.StepInto,
            (Key.F11, KeyModifiers.Shift) => DebugResumeActionKind.StepOut,
            _ => null
        };
        if (action is { } step && debugger.CanResume)
        {
            e.Handled = true;
            await debugger.ResumeAsync(step);
        }
    }
    private async void OnDetachClick(object? sender, RoutedEventArgs e) =>
        await ((DataContext as OwnedScriptDebuggerViewModel)?.DetachAsync() ?? Task.CompletedTask);

    private Task ResumeAsync(DebugResumeActionKind action) =>
        (DataContext as OwnedScriptDebuggerViewModel)?.ResumeAsync(action) ?? Task.CompletedTask;
}
