using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class DebuggerToolView
{
    private Flyout _localValueFlyout = null!;
    private Control _localValueContent = null!;
    private LocalValuePresentation? _localValue;
    private Control? _localValueKeyboardOrigin;
    private bool _restoreLocalValueFocus;
    private int _localValueRevision;

    private void ConfigureLocalValue()
    {
        _localValueFlyout = (Flyout)ViewLocalValueButton.Flyout!;
        _localValueContent = (Control)_localValueFlyout.Content!;
        _localValueContent.AddHandler(KeyDownEvent, OnLocalValueKeyDown, RoutingStrategies.Tunnel);
        DebuggerLocalsList.AddHandler(KeyDownEvent, OnInspectLocalKeyDown, RoutingStrategies.Tunnel);
        PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty) SyncLocalValue();
        };
    }

    private void OnInspectLocalKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is not { Key: Key.Enter, KeyModifiers: KeyModifiers.None } || !DebuggerLocalsList.IsKeyboardFocusWithin ||
            GetLocalValuePresentation(DebuggerLocalsList) is not { } capture) return;

        _localValueKeyboardOrigin = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control ?? capture.Origin;
        try { _localValueFlyout.ShowAt(ViewLocalValueButton); }
        finally { _localValueKeyboardOrigin = null; }
        e.Handled = _localValueFlyout.IsOpen;
    }

    private void OnLocalValueOpening(object? sender, EventArgs e)
    {
        _localValueRevision++;
        _localValue = GetLocalValuePresentation(_localValueKeyboardOrigin ?? ViewLocalValueButton);
        _localValueContent.DataContext = _localValue?.Local;
    }

    private LocalValuePresentation? GetLocalValuePresentation(Control origin) =>
        IsEffectivelyVisible && DebuggerLocalsList.IsEffectivelyVisible && _owner is { } owner &&
        owner.SelectedRunspace is { IsDebuggerStopped: true, IsWatchResumePending: false, IsApplyingDebuggerStop: false,
            IsApplyingDebuggerLocalProjection: false, IsDebuggerLocalsExpanded: true, CurrentDebuggerStop: { } stop,
            SelectedCallStackFrame: { } frame, SelectedDebuggerLocal: { } local } runspace &&
        ReferenceEquals(DebuggerLocalsList.SelectedItem, local) &&
        ReferenceEquals(DebuggerLocalsList.ItemsSource, runspace.DebuggerLocalRows) &&
        runspace.DebuggerLocalRows.Contains(local) && frame.FrameInfo.Locals.Any(item => ReferenceEquals(item, local.VariableInfo))
            ? new(owner, runspace, stop, frame, local, origin) : null;

    private bool IsCurrent(LocalValuePresentation capture) => GetLocalValuePresentation(capture.Origin) is { } current &&
        ReferenceEquals(current.Owner, capture.Owner) && ReferenceEquals(current.Runspace, capture.Runspace) &&
        ReferenceEquals(current.Stop, capture.Stop) && ReferenceEquals(current.Frame, capture.Frame) && ReferenceEquals(current.Local, capture.Local);

    private void OnLocalValueOpened(object? sender, EventArgs e)
    {
        SyncLocalValue();
        var revision = _localValueRevision;
        Dispatcher.UIThread.Post(() =>
        {
            if (revision != _localValueRevision || !_localValueFlyout.IsOpen || _localValue is not { } capture || !IsCurrent(capture))
                return;
            if (capture.Local.Structure is { Members: [var first, ..] } && LocalControl<TreeView>("DebuggerLocalMembers") is { } tree)
            {
                tree.SelectedItem = first;
                if (tree.ContainerFromItem(first)?.Focus(NavigationMethod.Tab) != true) tree.Focus(NavigationMethod.Tab);
            }
            else LocalControl<TextBox>("LocalValueBox")?.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    private void OnLocalValueClosed(object? sender, EventArgs e)
    {
        var capture = _localValue;
        var restore = _restoreLocalValueFocus;
        var revision = ++_localValueRevision;
        _localValue = null;
        _restoreLocalValueFocus = false;
        _localValueContent.DataContext = null;
        if (LocalControl<TreeView>("DebuggerLocalMembers") is { } tree) tree.SelectedItem = null;

        if (restore && capture is not null)
            Dispatcher.UIThread.Post(() =>
            {
                var focus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
                if (revision == _localValueRevision && IsCurrent(capture) && capture.Origin.IsEffectivelyVisible &&
                    (focus is null or TopLevel || ReferenceEquals(focus, ViewLocalValueButton)))
                    capture.Origin.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Loaded);
    }

    private void SyncLocalValue()
    {
        if (!_localValueFlyout.IsOpen) return;
        if (_localValue is not { } capture || !IsCurrent(capture)) _localValueFlyout.Hide();
        else RefreshLocalMemberActions(capture);
    }

    private void OnLocalMemberSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_localValue is { } capture) RefreshLocalMemberActions(capture);
    }

    private void RefreshLocalMemberActions(LocalValuePresentation capture)
    {
        var enabled = IsCurrent(capture) && LocalControl<TreeView>("DebuggerLocalMembers")?.SelectedItem is DebugCapturedLocalMember member &&
            capture.Owner.CanWatchCapturedLocalMember(capture.Runspace, capture.Local, member);
        if (LocalControl<Button>("AddLocalMemberWatch") is { } add) add.IsEnabled = enabled;
        if (LocalControl<Button>("PinLocalMemberWatch") is { } pin) pin.IsEnabled = enabled;
    }

    private void OnLocalMemberWatchClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { IsEffectivelyEnabled: true } button || !_localValueFlyout.IsOpen ||
            _localValue is not { } capture || !IsCurrent(capture) ||
            LocalControl<TreeView>("DebuggerLocalMembers")?.SelectedItem is not DebugCapturedLocalMember member ||
            capture.Owner.WatchCapturedLocalMember(capture.Runspace, capture.Local, member, pin: button.Name == "PinLocalMemberWatch") is null)
            return;
        _restoreLocalValueFocus = true;
        _localValueFlyout.Hide();
    }

    private async void OnLocalValueKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None } && _localValueFlyout.IsOpen)
        {
            e.Handled = true;
            _restoreLocalValueFocus = true;
            _localValueFlyout.Hide();
        }
        else if (e.Key is Key.C or Key.Insert && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta &&
            _localValue is { } capture && IsCurrent(capture) &&
            LocalControl<TreeView>("DebuggerLocalMembers") is { IsKeyboardFocusWithin: true, SelectedItem: DebugCapturedLocalMember member } &&
            TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            e.Handled = true;
            await clipboard.SetTextAsync(member.Value);
        }
    }

    private T? LocalControl<T>(string name) where T : Control => _localValueContent.GetVisualDescendants().OfType<T>()
        .FirstOrDefault(control => control.Name == name);

    private sealed record LocalValuePresentation(MainWindowViewModel Owner, RunspaceTabViewModel Runspace,
        DebugStopInfo Stop, DebuggerCallStackFrameViewModel Frame, DebuggerVariableViewModel Local, Control Origin);
}
