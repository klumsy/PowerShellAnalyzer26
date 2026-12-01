using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class OwnedScriptDebuggerWindow
{
    private Flyout _ownedWatchValueFlyout = null!;
    private Control _ownedWatchValueContent = null!;
    private TextBox _ownedWatchValueBox = null!;
    private WatchValuePresentation? _ownedWatchValue;
    private long _watchSelectionRevision;
    private bool _restoreWatchValueFocus;

    private void ConfigureOwnedWatchValue()
    {
        _ownedWatchValueFlyout = (Flyout)Resources["OwnedDebugWatchValueFlyout"]!;
        _ownedWatchValueContent = (Control)_ownedWatchValueFlyout.Content!;
        _ownedWatchValueBox = _ownedWatchValueContent.GetLogicalDescendants().OfType<TextBox>().Single();
        _ownedWatchValueContent.AddHandler(KeyDownEvent, OnOwnedWatchValueKeyDown, RoutingStrategies.Tunnel);
        _ownedWatchValueFlyout.Opened += (_, _) =>
        {
            var opening = _ownedWatchValue;
            Dispatcher.UIThread.Post(() =>
            {
                if (opening is not null && ReferenceEquals(_ownedWatchValue, opening) && IsCurrentWatchValue(opening))
                {
                    _ownedWatchValueBox.Focus(NavigationMethod.Tab);
                }
            }, DispatcherPriority.Loaded);
        };
        _ownedWatchValueFlyout.Closed += (_, _) => ReleaseOwnedWatchValue();
        OwnedDebugWatches.SelectionChanged += (_, e) =>
        {
            if (ReferenceEquals(e.Source, OwnedDebugWatches))
            {
                _watchSelectionRevision++;
                SyncOwnedWatchValue();
            }
        };
        PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty)
            {
                SyncOwnedWatchValue();
            }
        };
    }

    private WatchValuePresentation? GetWatchValuePresentation(Control origin) =>
        _debuggerOwner is { } owner && owner.CaptureSelectedWatchValue() is { } capture &&
        ReferenceEquals(OwnedDebugWatches.SelectedItem, capture.Row) ? new(owner, capture, origin, _watchSelectionRevision) : null;

    private bool IsCurrentWatchValue(WatchValuePresentation presentation) =>
        IsVisible && OwnedDebugWatches.IsEffectivelyVisible && ReferenceEquals(_debuggerOwner, presentation.Owner) &&
        presentation.Owner is { IsReviewingConditions: false, PendingHostPrompt: null } &&
        presentation.SelectionRevision == _watchSelectionRevision &&
        ReferenceEquals(OwnedDebugWatches.SelectedItem, presentation.Capture.Row) &&
        presentation.Owner.OwnsWatchValueCapture(presentation.Capture);

    private bool ShowOwnedWatchValue(WatchValuePresentation presentation)
    {
        if (_ownedWatchValue is not null || !IsCurrentWatchValue(presentation))
        {
            return false;
        }

        _ownedWatchValue = presentation;
        _ownedWatchValueContent.DataContext = presentation.Capture;
        _ownedWatchValueBox.CaretIndex = 0;
        presentation.Capture.Row.PropertyChanged += OnCapturedWatchChanged;
        presentation.Owner.Watches.CollectionChanged += OnCapturedWatchCollectionChanged;
        _ownedWatchValueFlyout.ShowAt(OwnedDebugWatches);
        if (!_ownedWatchValueFlyout.IsOpen)
        {
            ReleaseOwnedWatchValue();
            return false;
        }
        return true;
    }

    private void OnCapturedWatchChanged(object? sender, PropertyChangedEventArgs e) => SyncOwnedWatchValue();
    private void OnCapturedWatchCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncOwnedWatchValue();

    private void SyncOwnedWatchValue()
    {
        if (_ownedWatchValue is { } presentation && !IsCurrentWatchValue(presentation))
        {
            _ownedWatchValueFlyout.Hide();
        }
    }

    private void OnOwnedWatchValueKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None })
        {
            e.Handled = true;
            CloseOwnedWatchValue();
        }
    }

    private async void OnCopyOwnedWatchValueClick(object? sender, RoutedEventArgs e)
    {
        if (_ownedWatchValue is { } presentation && IsCurrentWatchValue(presentation) && Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(presentation.Capture.Text);
        }
    }

    private void OnCloseOwnedWatchValueClick(object? sender, RoutedEventArgs e) => CloseOwnedWatchValue();

    private void CloseOwnedWatchValue()
    {
        if (!_ownedWatchValueFlyout.IsOpen)
        {
            return;
        }
        _restoreWatchValueFocus = true;
        _ownedWatchValueFlyout.Hide();
    }

    private void ReleaseOwnedWatchValue()
    {
        var presentation = _ownedWatchValue;
        var restore = _restoreWatchValueFocus;
        _ownedWatchValue = null;
        _restoreWatchValueFocus = false;
        _ownedWatchValueContent.DataContext = null;
        if (presentation is null)
        {
            return;
        }

        presentation.Capture.Row.PropertyChanged -= OnCapturedWatchChanged;
        presentation.Owner.Watches.CollectionChanged -= OnCapturedWatchCollectionChanged;
        if (restore)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_ownedWatchValue is null && IsActive && IsCurrentWatchValue(presentation) &&
                    (FocusManager?.GetFocusedElement() is null or TopLevel || OwnedDebugWatches.IsKeyboardFocusWithin))
                {
                    if (!TryRestoreDebuggerFocus(presentation.Origin))
                    {
                        TryRestoreDebuggerFocus(OwnedDebugWatches);
                    }
                }
            }, DispatcherPriority.Loaded);
        }
    }

    private sealed record WatchValuePresentation(OwnedScriptDebuggerViewModel Owner,
        OwnedScriptDebuggerViewModel.WatchValueCapture Capture, Control Origin, long SelectionRevision);
}
