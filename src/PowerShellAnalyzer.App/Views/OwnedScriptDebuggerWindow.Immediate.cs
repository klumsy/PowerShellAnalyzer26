using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class OwnedScriptDebuggerWindow
{
    private string? _lastImmediateTranscript;

    private void OnOwnedImmediateToggleClick(object? sender, RoutedEventArgs e)
    {
        if (_debuggerOwner is { IsImmediatePaneOpen: true })
        {
            OwnedDebugImmediateInput.Focus();
        }
    }

    private async void OnOwnedImmediateActionClick(object? sender, RoutedEventArgs e)
    {
        DismissOwnedImmediateSignature();
        if (_debuggerOwner is { } debugger)
        {
            if (debugger.CanCancelImmediate)
            {
                await debugger.CancelImmediateAsync();
            }
            else
            {
                await debugger.EvaluateImmediateAsync();
            }
        }
    }

    private async void OnOwnedImmediateKeyDown(object? sender, KeyEventArgs e)
    {
        if (!IsVisible || _debuggerOwner is not { IsReviewingConditions: false, PendingHostPrompt: null } debugger)
        {
            return;
        }
        if (e is { Key: Key.I, KeyModifiers: KeyModifiers.Control | KeyModifiers.Alt })
        {
            e.Handled = true;
            debugger.IsImmediatePaneOpen = true;
            OwnedDebugImmediateInput.Focus();
        }
        else if (OwnedDebugImmediateInput.IsKeyboardFocusWithin &&
            (await HandleOwnedImmediateSignatureKeyAsync(debugger, e) || await HandleOwnedImmediateCompletionKeyAsync(debugger, e)))
        {
            return;
        }
        else if (OwnedDebugImmediateInput.IsKeyboardFocusWithin && e.KeyModifiers == KeyModifiers.None &&
            e.Key == Key.Enter)
        {
            e.Handled = true;
            DismissOwnedImmediateSignature();
            await debugger.EvaluateImmediateAsync();
        }
    }

    private void FollowOwnedImmediateOutput()
    {
        var debugger = _debuggerOwner;
        var transcript = debugger is { IsImmediatePaneOpen: true } ? debugger.ImmediateTranscript : null;
        if (string.Equals(transcript, _lastImmediateTranscript, StringComparison.Ordinal))
        {
            return;
        }
        _lastImmediateTranscript = transcript;
        if (transcript is not null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_debuggerOwner, debugger) && debugger is { IsImmediatePaneOpen: true } &&
                    ReferenceEquals(transcript, _lastImmediateTranscript) && !OwnedDebugImmediateOutput.IsKeyboardFocusWithin)
                {
                    OwnedDebugImmediateOutput.CaretIndex = transcript.Length;
                }
            }, DispatcherPriority.Render);
        }
    }
}
