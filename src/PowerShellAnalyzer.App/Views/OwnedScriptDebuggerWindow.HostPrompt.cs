using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class OwnedScriptDebuggerWindow
{
    private OwnedScriptDebuggerViewModel? _displayedHostPromptOwner;
    private HostPromptRequest? _displayedHostPrompt;
    private Control? _lastDebuggerFocus;
    private bool _hostPromptHadFocus;
    private HostPromptRequest? _focusOnExplicitShow;
    private int _hostPromptFocusRevision;

    private void ConfigureOwnedHostPrompt()
    {
        OwnedDebugHostPrompt.SubmitPrompt = (prompt, response) =>
            GetOwnedHostPromptOwner(prompt)?.TryReplyToHostPrompt(prompt, response) == true;
        OwnedDebugHostPrompt.StopPromptAsync = prompt =>
            GetOwnedHostPromptOwner(prompt)?.TryCancelHostPromptAsync(prompt) ?? Task.FromResult(false);

        PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty)
            {
                _hostPromptFocusRevision++;
                SyncOwnedHostPrompt();
            }
        };
        Activated += (_, _) => QueueShownHostPromptFocus();
        Deactivated += (_, _) => _hostPromptFocusRevision++;
        AddHandler(KeyDownEvent, (_, _) => _focusOnExplicitShow = null, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, (_, _) => _focusOnExplicitShow = null, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(GotFocusEvent, OnDebuggerGotFocus, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    internal void FocusPendingHostPromptOnShow()
    {
        _focusOnExplicitShow = _displayedHostPrompt;
        QueueShownHostPromptFocus();
    }

    private void QueueShownHostPromptFocus()
    {
        if (!IsActive || _focusOnExplicitShow is not { } prompt)
        {
            return;
        }

        // Native activation can restore the old control after Show. Actual keyboard or pointer
        // input takes priority, but a native focus restoration does not cancel this explicit Show.
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible && IsActive && ReferenceEquals(_focusOnExplicitShow, prompt) &&
                GetOwnedHostPromptOwner(prompt) is not null && OwnedDebugHostPrompt.IsEffectivelyVisible)
            {
                _focusOnExplicitShow = null;
                OwnedDebugHostPrompt.FocusInput();
            }
        }, DispatcherPriority.Background);
    }

    private OwnedScriptDebuggerViewModel? GetOwnedHostPromptOwner(HostPromptRequest prompt) =>
        IsVisible && _debuggerOwner is { } owner && ReferenceEquals(owner, DataContext) &&
        ReferenceEquals(owner, _displayedHostPromptOwner) && ReferenceEquals(prompt, _displayedHostPrompt) &&
        ReferenceEquals(prompt, owner.PendingHostPrompt) ? owner : null;

    private void SyncOwnedHostPrompt()
    {
        var prompt = IsVisible ? _debuggerOwner?.PendingHostPrompt : null;
        var owner = prompt is null ? null : _debuggerOwner;
        if (ReferenceEquals(prompt, _displayedHostPrompt) && ReferenceEquals(owner, _displayedHostPromptOwner))
        {
            return;
        }

        var previousFocus = FocusManager?.GetFocusedElement();
        // Send can disable its focused button before the close event reaches the window.
        var wasInCard = OwnedDebugHostPrompt.IsKeyboardFocusWithin ||
            _hostPromptHadFocus && (previousFocus is null || ReferenceEquals(previousFocus, this));
        _hostPromptFocusRevision++;
        _focusOnExplicitShow = null;
        _hostPromptHadFocus = prompt is not null && wasInCard;
        _displayedHostPromptOwner = owner;
        _displayedHostPrompt = prompt;
        // Hiding clears the card's draft, not the invocation's pending request.
        OwnedDebugHostPrompt.ShowPrompt(prompt);

        if (IsVisible && IsActive && (prompt is not null || wasInCard))
        {
            QueueHostPromptFocus(prompt, previousFocus);
        }
    }

    private void OnDebuggerGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is Control control && control is not TopLevel && ReferenceEquals(GetTopLevel(control), this))
        {
            _hostPromptHadFocus = ReferenceEquals(control, OwnedDebugHostPrompt) || OwnedDebugHostPrompt.IsVisualAncestorOf(control);
            if (!_hostPromptHadFocus)
            {
                _lastDebuggerFocus = control;
            }
            _hostPromptFocusRevision++;
        }
    }

    private void QueueHostPromptFocus(HostPromptRequest? prompt, IInputElement? previousFocus)
    {
        var revision = _hostPromptFocusRevision;
        Dispatcher.UIThread.Post(() =>
        {
            var focused = FocusManager?.GetFocusedElement();
            if (revision != _hostPromptFocusRevision || !IsVisible || !IsActive ||
                !ReferenceEquals(prompt, _displayedHostPrompt) ||
                (!ReferenceEquals(focused, previousFocus) && focused is not null && !ReferenceEquals(focused, this)))
            {
                return;
            }

            if (prompt is not null)
            {
                if (GetOwnedHostPromptOwner(prompt) is not null && OwnedDebugHostPrompt.IsEffectivelyVisible)
                {
                    OwnedDebugHostPrompt.FocusInput();
                }
            }
            else if (!TryRestoreDebuggerFocus(_lastDebuggerFocus) && !TryRestoreDebuggerFocus(OwnedDebugOutput))
            {
                TryRestoreDebuggerFocus(OwnedDebugHide);
            }
        }, DispatcherPriority.Loaded);
    }

    private bool TryRestoreDebuggerFocus(Control? control) =>
        control is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } &&
        ReferenceEquals(GetTopLevel(control), this) && control.Focus(NavigationMethod.Tab);
}
