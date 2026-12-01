using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class OwnedScriptDebuggerWindow
{
    private OwnedScriptDebuggerViewModel.ImmediateSignatureScope? _immediateSignatureScope;
    private CancellationTokenSource? _immediateSignatureRequest;
    private CommandSignatureDraftAnchor? _immediateSignatureAnchor;

    private void ConfigureOwnedImmediateSignature()
    {
        var input = OwnedDebugImmediateInput;
        input.LostFocus += (_, _) => DismissOwnedImmediateSignature();
        Deactivated += (_, _) => DismissOwnedImmediateSignature();
        input.TextChanged += (_, _) => TrackOwnedImmediateSignatureInput();
        input.GetObservable(TextBox.CaretIndexProperty).Subscribe(_ => TrackOwnedImmediateSignatureInput());
        input.GetObservable(TextBox.SelectionStartProperty).Subscribe(_ => TrackOwnedImmediateSignatureInput());
        input.GetObservable(TextBox.SelectionEndProperty).Subscribe(_ => TrackOwnedImmediateSignatureInput());
        input.LayoutUpdated += (_, _) => SyncOwnedImmediateSignature();
    }

    private async Task<bool> HandleOwnedImmediateSignatureKeyAsync(OwnedScriptDebuggerViewModel debugger, KeyEventArgs e)
    {
        if (e is { Key: Key.Space, KeyModifiers: KeyModifiers.Control | KeyModifiers.Shift })
        {
            e.Handled = true;
            DismissOwnedImmediateSignature();
            debugger.DismissImmediateCompletion();
            if (debugger.CaptureImmediateSignatureScope() is { } scope && HasOwnedImmediateSignatureInput)
            {
                _immediateSignatureScope = scope;
                await QueryOwnedImmediateSignatureAsync(debugger, scope, refresh: false);
            }
            return true;
        }

        if (_immediateSignatureScope is null || e.KeyModifiers != KeyModifiers.None)
        {
            return false;
        }

        if (e.Key == Key.Escape)
        {
            DismissOwnedImmediateSignature();
            return e.Handled = true;
        }
        if (e.Key is Key.PageUp or Key.PageDown && OwnedDebugImmediateSignaturePopup.IsOpen &&
            OwnedDebugImmediateSignatureCard.DataContext is CommandSignatureViewModel signature)
        {
            if (!signature.IsRefreshing)
            {
                signature.ShiftSelection(e.Key == Key.PageUp ? -1 : 1);
            }
            return e.Handled = true;
        }
        return false;
    }

    private bool HasOwnedImmediateSignatureFocus => IsVisible && OwnedDebugImmediateInput.IsEffectivelyVisible &&
        OwnedDebugImmediateInput.IsFocused;

    private bool HasOwnedImmediateSignatureInput => HasOwnedImmediateSignatureFocus &&
        OwnedDebugImmediateInput.SelectionStart == OwnedDebugImmediateInput.SelectionEnd;

    private void TrackOwnedImmediateSignatureInput()
    {
        if (_immediateSignatureScope is not { } scope || _debuggerOwner is not { } debugger)
        {
            return;
        }
        if (_immediateSignatureAnchor?.Rebase(OwnedDebugImmediateInput.Text ?? "") is not { } anchor ||
            !HasOwnedImmediateSignatureFocus || !debugger.OwnsImmediateSignatureScope(scope) ||
            OwnedDebugImmediateSignatureCard.DataContext is not CommandSignatureViewModel previous)
        {
            DismissOwnedImmediateSignature();
            return;
        }

        _immediateSignatureAnchor = anchor;
        previous.IsRefreshing = true;
        _ = QueryOwnedImmediateSignatureAsync(debugger, scope, refresh: true);
    }

    private async Task QueryOwnedImmediateSignatureAsync(OwnedScriptDebuggerViewModel debugger,
        OwnedScriptDebuggerViewModel.ImmediateSignatureScope scope, bool refresh)
    {
        _immediateSignatureRequest?.Cancel();
        using var request = new CancellationTokenSource();
        _immediateSignatureRequest = request;
        var applied = false;
        try
        {
            if (refresh)
            {
                await Task.Delay(90, request.Token);
            }
            var input = OwnedDebugImmediateInput;
            var text = input.Text ?? "";
            var caret = input.CaretIndex;
            if (!IsCurrent() || refresh && (_immediateSignatureAnchor?.Text != text || caret <= _immediateSignatureAnchor.Start))
            {
                return;
            }

            var help = await debugger.QueryImmediateSignatureAsync(scope, text, caret, request.Token);
            if (!IsCurrent() || text != input.Text || caret != input.CaretIndex ||
                help is not { Signatures.Count: > 0 } || CommandSignatureDraftAnchor.Create(text, help) is not { } anchor)
            {
                return;
            }

            if (refresh)
            {
                if (_immediateSignatureAnchor?.Matches(anchor) != true ||
                    OwnedDebugImmediateSignatureCard.DataContext is not CommandSignatureViewModel previous)
                {
                    return;
                }
                OwnedDebugImmediateSignatureCard.DataContext = previous.WithRefreshedHelp(help);
            }
            else
            {
                OwnedDebugImmediateSignatureCard.DataContext = new CommandSignatureViewModel(help);
            }
            _immediateSignatureAnchor = anchor;
            applied = true;
            SyncOwnedImmediateSignature();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (InvalidOperationException) when (!IsCurrent())
        {
        }
        finally
        {
            if (ReferenceEquals(_immediateSignatureRequest, request))
            {
                _immediateSignatureRequest = null;
                if (!applied)
                {
                    DismissOwnedImmediateSignature();
                }
            }
        }

        bool IsCurrent() => ReferenceEquals(_immediateSignatureRequest, request) && !request.IsCancellationRequested &&
            ReferenceEquals(_immediateSignatureScope, scope) && ReferenceEquals(_debuggerOwner, debugger) &&
            HasOwnedImmediateSignatureInput && debugger.OwnsImmediateSignatureScope(scope);
    }

    private void SyncOwnedImmediateSignature()
    {
        if (_immediateSignatureScope is not { } scope)
        {
            return;
        }
        if (!HasOwnedImmediateSignatureFocus || _debuggerOwner?.OwnsImmediateSignatureScope(scope) != true)
        {
            DismissOwnedImmediateSignature();
            return;
        }
        if (OwnedDebugImmediateSignatureCard.DataContext is not CommandSignatureViewModel ||
            OwnedDebugImmediateInput.TranslatePoint(default, this) is not { } origin ||
            OwnedDebugImmediateInput.TranslatePoint(default, OwnedDebugImmediatePane) is not { } inPane)
        {
            return;
        }

        var input = OwnedDebugImmediateInput;
        var popup = OwnedDebugImmediateSignaturePopup;
        var available = Math.Max(0, OwnedDebugImmediatePane.Bounds.Width - inPane.X - 4);
        var width = Math.Min(480, available);
        var presenter = input.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
        var caret = presenter?.TranslatePoint(presenter.TextLayout.HitTestTextPosition(input.CaretIndex).TopLeft, input)?.X ?? 0;
        var offset = Math.Clamp(caret, 0, Math.Max(0, Math.Min(input.Bounds.Width, available - width)));
        popup.PlacementRect = new Rect(offset, 0, 1, input.Bounds.Height);
        popup.Width = width;
        popup.MaxHeight = Math.Clamp(Math.Max(origin.Y, ClientSize.Height - origin.Y - input.Bounds.Height), 0, 164);
        popup.IsOpen = width >= 180 && popup.MaxHeight >= 88;
    }

    private void DismissOwnedImmediateSignature()
    {
        _immediateSignatureScope = null;
        _immediateSignatureAnchor = null;
        var request = _immediateSignatureRequest;
        _immediateSignatureRequest = null;
        request?.Cancel();
        OwnedDebugImmediateSignaturePopup.IsOpen = false;
        OwnedDebugImmediateSignatureCard.DataContext = null;
    }
}
