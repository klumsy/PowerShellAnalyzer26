using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class OwnedScriptDebuggerWindow
{
    private Flyout _ownedLocalValueFlyout = null!;
    private Control _ownedLocalValueContent = null!;
    private LocalValuePresentation? _ownedLocalValue;
    private int _ownedLocalValueRevision;
    private bool _restoreLocalValueFocus;
    private DebuggerLocalValueWindow? _ownedLocalEditor;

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

    private async void OnSetOwnedLocalValueClick(object? sender, RoutedEventArgs e)
    {
        if (_ownedLocalEditor is not null || !IsVisible || _debuggerOwner is not { } owner || owner.CaptureLocalEdit() is not { } edit ||
            !ReferenceEquals(OwnedDebugLocals.SelectedItem, edit.Capture.Local)) return;

        _ownedLocalValueFlyout.Hide();
        var editor = _ownedLocalEditor = new DebuggerLocalValueWindow(edit, (text, token) => owner.ApplyLocalEditAsync(edit, text, token));
        owner.PropertyChanged += OnContextChanged;
        try
        {
            await editor.ShowDialog(this);
        }
        finally
        {
            owner.PropertyChanged -= OnContextChanged;
            _ownedLocalEditor = null;
            if (IsVisible && ReferenceEquals(_debuggerOwner, owner) && owner.StopId == edit.Capture.Frame.StopId &&
                OwnedDebugSetLocalButton.IsEffectivelyEnabled)
                OwnedDebugSetLocalButton.Focus();
        }

        void OnContextChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (!edit.IsPublishing && editor.IsVisible && (!IsVisible || !owner.OwnsLocalEdit(edit))) editor.Close();
        }
    }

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
        if (!IsVisible && _ownedLocalEditor is { IsVisible: true } editor) editor.Close();
        if (_ownedLocalValue is { } presentation && !IsCurrent(presentation))
        {
            _ownedLocalValueFlyout.Hide();
        }
        else if (_ownedLocalValue is { } current)
        {
            SyncOwnedLocalMemberActions(current);
        }
    }

    private void FocusOwnedLocalValue()
    {
        var revision = _ownedLocalValueRevision;
        Dispatcher.UIThread.Post(() =>
        {
            if (revision != _ownedLocalValueRevision || !_ownedLocalValueFlyout.IsOpen ||
                _ownedLocalValue is not { } presentation || !IsCurrent(presentation))
            {
                return;
            }
            if (presentation.Capture.Local.Structure is { Members: [var first, ..] } &&
                GetOwnedLocalMembersTree() is { } tree)
            {
                tree.SelectedItem = first;
                if (tree.ContainerFromItem(first)?.Focus(NavigationMethod.Tab) != true)
                {
                    tree.Focus(NavigationMethod.Tab);
                }
            }
            else if (_ownedLocalValueContent.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(box => box.Name == "OwnedDebugCapturedValue") is { } value)
            {
                value.Focus(NavigationMethod.Tab);
            }
        }, DispatcherPriority.Loaded);
    }

    private TreeView? GetOwnedLocalMembersTree() => _ownedLocalValueContent.GetVisualDescendants().OfType<TreeView>()
        .FirstOrDefault(tree => tree.Name == "OwnedDebugCapturedMembers");

    private void OnOwnedLocalMemberSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_ownedLocalValue is { } presentation)
        {
            SyncOwnedLocalMemberActions(presentation);
        }
    }

    private void SyncOwnedLocalMemberActions(LocalValuePresentation presentation)
    {
        var enabled = IsCurrent(presentation) && GetOwnedLocalMembersTree()?.SelectedItem is DebugCapturedLocalMember member &&
            presentation.Owner.CanWatchLocalMember(presentation.Capture, member);
        foreach (var button in _ownedLocalValueContent.GetVisualDescendants().OfType<Button>().Where(button =>
            button.Name is "OwnedDebugAddLocalMemberWatch" or "OwnedDebugPinLocalMemberWatch"))
        {
            button.IsEnabled = enabled;
        }
    }

    private void OnOwnedLocalMemberWatchClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { IsEffectivelyEnabled: true } button || !_ownedLocalValueFlyout.IsOpen ||
            _ownedLocalValue is not { } presentation || !IsCurrent(presentation) ||
            GetOwnedLocalMembersTree()?.SelectedItem is not DebugCapturedLocalMember member ||
            presentation.Owner.WatchLocalMember(presentation.Capture, member, pin: button.Name == "OwnedDebugPinLocalMemberWatch")
                is not { } watch)
        {
            return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            var owner = presentation.Owner;
            var focus = FocusManager?.GetFocusedElement();
            if (ReferenceEquals(_debuggerOwner, owner) && owner.IsWatchPaneOpen && owner.StopId == presentation.Capture.Frame.StopId &&
                ReferenceEquals(owner.SelectedWatch, watch) && OwnedDebugWatches.IsEffectivelyVisible &&
                (focus is null or TopLevel || ReferenceEquals(focus, presentation.Origin) || OwnedDebugLocals.IsKeyboardFocusWithin))
            {
                OwnedDebugWatches.Focus(NavigationMethod.Tab);
            }
        }, DispatcherPriority.Loaded);
    }

    private async void OnOwnedLocalValueKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None } && _ownedLocalValue is not null)
        {
            e.Handled = true;
            _restoreLocalValueFocus = true;
            _ownedLocalValueFlyout.Hide();
        }
        else if (e.Key == Key.C && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta &&
            _ownedLocalValue is { } presentation && IsCurrent(presentation) &&
            GetOwnedLocalMembersTree() is { IsKeyboardFocusWithin: true, SelectedItem: DebugCapturedLocalMember member } &&
            Clipboard is { } clipboard)
        {
            e.Handled = true;
            await clipboard.SetTextAsync(member.Value);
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
