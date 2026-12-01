using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class OwnedScriptDebuggerWindow
{
    private Flyout _ownedLocalValueFlyout = null!;
    private Control _ownedLocalValueContent = null!;
    private LocalValuePresentation? _ownedLocalValue;
    private int _ownedLocalValueRevision;
    private bool _restoreLocalValueFocus;

    private void ConfigureOwnedLocalValue()
    {
        _ownedLocalValueFlyout = (Flyout)Resources["OwnedDebugLocalValueFlyout"]!;
        _ownedLocalValueContent = (Control)_ownedLocalValueFlyout.Content!;
        _ownedLocalValueContent.AddHandler(KeyDownEvent, OnOwnedLocalValueKeyDown, RoutingStrategies.Tunnel);
        _ownedLocalValueFlyout.Opened += (_, _) => FocusOwnedLocalValue();
        _ownedLocalValueFlyout.Closed += (_, _) => ReleaseOwnedLocalValue();
        OwnedDebugLocals.AddHandler(KeyDownEvent, OnViewLocalValueKeyDown, RoutingStrategies.Tunnel);
        PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty)
            {
                SyncOwnedLocalValue();
            }
        };
    }

    private void OnViewLocalValueClick(object? sender, RoutedEventArgs e) => ShowOwnedLocalValue(OwnedDebugViewLocalButton);

    private void OnViewLocalValueKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.None } && OwnedDebugLocals.IsKeyboardFocusWithin &&
            ShowOwnedLocalValue(FocusManager?.GetFocusedElement() as Control ?? OwnedDebugLocals))
        {
            e.Handled = true;
        }
    }

    private bool ShowOwnedLocalValue(Control origin)
    {
        if (_ownedLocalValue is not null)
        {
            return true;
        }
        if (!IsVisible || _debuggerOwner is not { IsWatchPaneOpen: false } owner || owner.GetLocalCapture() is not { } capture ||
            !ReferenceEquals(OwnedDebugLocals.ItemsSource, owner.VisibleLocals) ||
            !ReferenceEquals(OwnedDebugLocals.SelectedItem, capture.Local))
        {
            return false;
        }

        _ownedLocalValueRevision++;
        _ownedLocalValue = new(owner, capture, origin);
        _ownedLocalValueContent.DataContext = capture.Local;
        _ownedLocalValueFlyout.ShowAt(OwnedDebugViewLocalButton);
        if (!_ownedLocalValueFlyout.IsOpen)
        {
            ReleaseOwnedLocalValue();
            return false;
        }
        return true;
    }

    private bool IsCurrent(LocalValuePresentation presentation) => IsVisible &&
        ReferenceEquals(_debuggerOwner, presentation.Owner) && !presentation.Owner.IsWatchPaneOpen &&
        presentation.Capture.IsSameCapture(presentation.Owner.GetLocalCapture());

    private void SyncOwnedLocalValue()
    {
        if (_ownedLocalValue is { } presentation && !IsCurrent(presentation))
        {
            _ownedLocalValueFlyout.Hide();
        }
    }

    private void FocusOwnedLocalValue()
    {
        var revision = _ownedLocalValueRevision;
        Dispatcher.UIThread.Post(() =>
        {
            if (revision == _ownedLocalValueRevision && _ownedLocalValueFlyout.IsOpen &&
                _ownedLocalValue is { } presentation && IsCurrent(presentation) &&
                _ownedLocalValueContent.GetVisualDescendants().OfType<TextBox>()
                    .FirstOrDefault(box => box.Name == "OwnedDebugCapturedValue") is { } value)
            {
                value.Focus(NavigationMethod.Tab);
            }
        }, DispatcherPriority.Loaded);
    }

    private void OnOwnedLocalValueKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None } && _ownedLocalValue is not null)
        {
            e.Handled = true;
            _restoreLocalValueFocus = true;
            _ownedLocalValueFlyout.Hide();
        }
    }

    private void ReleaseOwnedLocalValue()
    {
        var presentation = _ownedLocalValue;
        var restoreFocus = _restoreLocalValueFocus;
        var revision = ++_ownedLocalValueRevision;
        _ownedLocalValue = null;
        _restoreLocalValueFocus = false;
        _ownedLocalValueContent.DataContext = null;
        if (!restoreFocus || presentation is null)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            var focused = FocusManager?.GetFocusedElement();
            if (revision == _ownedLocalValueRevision && IsActive && IsCurrent(presentation) &&
                (focused is null or TopLevel || ReferenceEquals(focused, OwnedDebugViewLocalButton)))
            {
                if (!TryRestoreDebuggerFocus(presentation.Origin))
                {
                    TryRestoreDebuggerFocus(OwnedDebugLocals);
                }
            }
        }, DispatcherPriority.Loaded);
    }

    private sealed record LocalValuePresentation(OwnedScriptDebuggerViewModel Owner,
        OwnedScriptDebuggerViewModel.LocalCapture Capture, Control Origin);
}
