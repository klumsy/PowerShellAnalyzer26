using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class OwnedScriptDebuggerWindow : Window
{
    private bool _allowClose;
    private OwnedScriptDebuggerViewModel? _reviewOwner;
    private bool _showingReview;
    private bool _reviewFocusPending;
    private int _reviewFocusRevision;

    public OwnedScriptDebuggerWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => SetReviewOwner(DataContext as OwnedScriptDebuggerViewModel);
        Closed += (_, _) => SetReviewOwner(null);
        Activated += (_, _) => RetryReviewFocus();
        AddHandler(KeyDownEvent, OnReviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnStopNavigationKeyDown, RoutingStrategies.Tunnel);
    }

    private void SetReviewOwner(OwnedScriptDebuggerViewModel? debugger)
    {
        if (_reviewOwner is not null)
        {
            _reviewOwner.PropertyChanged -= OnReviewStateChanged;
        }
        _reviewFocusRevision++;
        _reviewOwner = debugger;
        _showingReview = false;
        _reviewFocusPending = false;
        if (debugger is not null)
        {
            debugger.PropertyChanged += OnReviewStateChanged;
            OnReviewStateChanged(debugger, new PropertyChangedEventArgs(string.Empty));
        }
    }

    private void OnReviewStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_reviewOwner is not { } debugger || !ReferenceEquals(sender, debugger) ||
            debugger.IsReviewingConditions == _showingReview)
        {
            return;
        }

        var reviewing = _showingReview = _reviewFocusPending = debugger.IsReviewingConditions;
        QueueReviewFocus(debugger, reviewing);
    }

    private void RetryReviewFocus()
    {
        if (!_reviewFocusPending || _reviewOwner is not { IsReviewingConditions: true } debugger)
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
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None } && _reviewOwner is { IsReviewingConditions: true } debugger)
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
        if (e is { Key: Key.Home, KeyModifiers: KeyModifiers.Alt })
        {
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
            if (frame.Excerpt is null || !ReferenceEquals(OwnedDebugSource.Excerpt, frame.Excerpt) ||
                !OwnedDebugSource.TextArea.Focus(NavigationMethod.Tab))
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

    private async void OnContinueClick(object? sender, RoutedEventArgs e) => await ResumeAsync(DebugResumeActionKind.Continue);
    private async void OnPauseClick(object? sender, RoutedEventArgs e) =>
        await ((DataContext as OwnedScriptDebuggerViewModel)?.PauseAsync() ?? Task.CompletedTask);
    private async void OnStepIntoClick(object? sender, RoutedEventArgs e) => await ResumeAsync(DebugResumeActionKind.StepInto);
    private async void OnStepOverClick(object? sender, RoutedEventArgs e) => await ResumeAsync(DebugResumeActionKind.StepOver);
    private async void OnStepOutClick(object? sender, RoutedEventArgs e) => await ResumeAsync(DebugResumeActionKind.StepOut);
    private async void OnStopClick(object? sender, RoutedEventArgs e) => await ResumeAsync(DebugResumeActionKind.Stop);
    private async void OnDetachClick(object? sender, RoutedEventArgs e) =>
        await ((DataContext as OwnedScriptDebuggerViewModel)?.DetachAsync() ?? Task.CompletedTask);

    private Task ResumeAsync(DebugResumeActionKind action) =>
        (DataContext as OwnedScriptDebuggerViewModel)?.ResumeAsync(action) ?? Task.CompletedTask;
}
