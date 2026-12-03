using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private CancellationTokenSource? _commandSignatureRequest;
    private CommandSignatureScope? _commandSignatureScope;
    private CommandSignatureDraftAnchor? _commandSignatureAnchor;
    private readonly MethodOpeningSignatureRequest _methodOpeningSignature = new();
    internal bool IsMethodOpeningSignaturePending => _methodOpeningSignature.IsPending;

    private async Task ShowCommandSignatureHelpAsync(MainWindowViewModel viewModel)
    {
        DismissCommandSignatureHelp();
        DismissCommandSuggestions();
        if (_trackedRunspace is not { } runspace ||
            !CommandBox.IsFocused || string.IsNullOrWhiteSpace(CommandBox.Text))
        {
            return;
        }

        var isPaused = runspace.IsDebuggerStopped;
        var stop = MainWindowViewModel.GetPausedSignatureStop(runspace);
        if (isPaused && stop is null)
        {
            viewModel.StatusText = "Signature help needs a verified local debugger frame.";
            return;
        }
        if (!isPaused && runspace.IsBusy)
        {
            return;
        }

        var scope = new CommandSignatureScope(viewModel, runspace, stop,
            isPaused ? runspace.SelectedCallStackFrame : null, runspace.DebuggerCommandContextVersion);
        if (!IsCommandSignatureScopeCurrent(scope))
        {
            return;
        }
        _commandSignatureScope = scope;
        viewModel.BeginCommandSignatureHelp(runspace);
        await QueryCommandSignatureHelpAsync(scope, refresh: false);
    }

    private async void OnCommandMethodTextInput(object? sender, TextInputEventArgs e)
    {
        if (e is { Text: "(", Handled: true })
        {
            await TryOpenCommandMethodSignatureAsync();
        }
    }

    private async Task TryOpenCommandMethodSignatureAsync()
    {
        if (_viewModel is not { } owner || _trackedRunspace is not { } runspace ||
            CommandBox.Text is not { } text || !MethodOpeningSignatureRequest.HasOpener(text, CommandBox.CaretIndex) ||
            CommandBox.SelectionStart != CommandBox.SelectionEnd)
        {
            return;
        }

        var caret = CommandBox.CaretIndex;
        var revision = runspace.CommandTextRevision;
        var stop = MainWindowViewModel.GetPausedSignatureStop(runspace);
        var scope = new CommandSignatureScope(owner, runspace, stop,
            stop is not null ? runspace.SelectedCallStackFrame : null, runspace.DebuggerCommandContextVersion);
        if (!IsCommandSignatureScopeCurrent(scope) || !HasCommandSignatureInput(scope, text, caret, revision))
        {
            return;
        }

        var help = await _methodOpeningSignature.QueryAsync(runspace.Session, text, caret, stop,
            caller: scope.Frame is { Index: > 0 } caller ? caller.FrameInfo : null);
        if (help is null || !IsCommandSignatureScopeCurrent(scope) || !HasCommandSignatureInput(scope, text, caret, revision) ||
            CommandBox.SelectionStart != CommandBox.SelectionEnd ||
            CommandSignatureDraftAnchor.Create(text, help) is not { } anchor)
        {
            return;
        }

        DismissCommandSignatureHelp();
        DismissCommandSuggestions();
        _commandSignatureScope = scope;
        owner.BeginCommandSignatureHelp(runspace);
        _commandSignatureAnchor = anchor;
        ReplSignatureCard.DataContext = new CommandSignatureViewModel(help);
        UpdateCommandSignaturePlacement();
    }

    private bool IsCommandSignatureScopeCurrent(CommandSignatureScope scope) =>
        ReferenceEquals(_viewModel, scope.ViewModel) && ReferenceEquals(_trackedRunspace, scope.Runspace) &&
        ReferenceEquals(scope.ViewModel.SelectedRunspace, scope.Runspace) && CommandBox.IsFocused &&
        CommandBox.IsEffectivelyVisible && scope.Runspace.PendingHostPrompt is null &&
        scope.Runspace.DebuggerCommandContextVersion == scope.Revision &&
        (scope.Stop is null
            ? !scope.Runspace.IsBusy && !scope.Runspace.IsDebuggerStopped && scope.Runspace.CurrentDebuggerStop is null
            : ReferenceEquals(MainWindowViewModel.GetPausedSignatureStop(scope.Runspace), scope.Stop) &&
                ReferenceEquals(scope.Runspace.SelectedCallStackFrame, scope.Frame));

    private void OnCommandSignatureInputChanged(bool caretChanged)
    {
        _methodOpeningSignature.Cancel();
        if (_commandSignatureScope is not { } scope)
        {
            return;
        }
        if (_commandSignatureAnchor?.Rebase(CommandBox.Text ?? string.Empty) is not { } anchor ||
            !IsCommandSignatureScopeCurrent(scope) || caretChanged && CommandBox.CaretIndex <= anchor.Start ||
            ReplSignatureCard.DataContext is not CommandSignatureViewModel signature)
        {
            DismissCommandSignatureHelp();
            return;
        }

        _commandSignatureAnchor = anchor;
        CancelCommandSignatureRequest();
        signature.IsRefreshing = true;
        _ = QueryCommandSignatureHelpAsync(scope, refresh: true);
    }

    private async Task QueryCommandSignatureHelpAsync(CommandSignatureScope scope, bool refresh)
    {
        using var request = new CancellationTokenSource();
        _commandSignatureRequest = request;
        var applied = false;
        try
        {
            if (refresh)
            {
                // Text and caret move separately during a single native TextBox edit.
                await Task.Delay(TimeSpan.FromMilliseconds(90), request.Token);
            }
            request.Token.ThrowIfCancellationRequested();
            var text = CommandBox.Text ?? string.Empty;
            var caret = CommandBox.CaretIndex;
            var draftRevision = scope.Runspace.CommandTextRevision;
            if (!IsCommandSignatureScopeCurrent(scope) || string.IsNullOrWhiteSpace(text) ||
                refresh && (_commandSignatureAnchor is not { } anchor || anchor.Text != text || caret <= anchor.Start ||
                    CommandBox.SelectionStart != CommandBox.SelectionEnd ||
                    ReplSignatureCard.DataContext is not CommandSignatureViewModel { IsMethodSignature: true } &&
                    !await Task.Run(() => PowerShellScriptParseService.CanParseGuardedEditorSource(text), request.Token)))
            {
                return;
            }
            request.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_commandSignatureScope, scope) || !IsCommandSignatureScopeCurrent(scope) ||
                !HasCommandSignatureInput(scope, text, caret, draftRevision))
            {
                return;
            }

            var help = await scope.ViewModel.GetSignatureHelpAsync(scope.Runspace, text, caret, scope.Stop, request.Token);
            if (request.IsCancellationRequested || !ReferenceEquals(_commandSignatureRequest, request) ||
                !ReferenceEquals(_commandSignatureScope, scope) || !IsCommandSignatureScopeCurrent(scope) ||
                !HasCommandSignatureInput(scope, text, caret, draftRevision) ||
                refresh && CommandBox.SelectionStart != CommandBox.SelectionEnd)
            {
                return;
            }

            if (help is { Signatures.Count: > 0 })
            {
                var current = CommandSignatureDraftAnchor.Create(text, help);
                if (refresh)
                {
                    if (_commandSignatureAnchor?.Matches(current) != true ||
                        ReplSignatureCard.DataContext is not CommandSignatureViewModel previous)
                    {
                        return;
                    }
                    ReplSignatureCard.DataContext = previous.WithRefreshedHelp(help);
                }
                else
                {
                    ReplSignatureCard.DataContext = new CommandSignatureViewModel(help);
                }
                _commandSignatureAnchor = current;
                applied = true;
                UpdateCommandSignaturePlacement();
            }
            else if (!refresh)
            {
                scope.ViewModel.StatusText = scope.Stop is not null ? "No loaded static signature at the caret." :
                    "No signature is available at the caret.";
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            // The request no longer belongs to the current draft.
        }
        catch (InvalidOperationException) when (request.IsCancellationRequested)
        {
            // A retired runspace or debugger can reject an outstanding request.
        }
        finally
        {
            if (ReferenceEquals(_commandSignatureRequest, request))
            {
                _commandSignatureRequest = null;
                if (!applied)
                {
                    DismissCommandSignatureHelp(cancelOpening: false);
                }
            }
        }
    }

    private bool HasCommandSignatureInput(CommandSignatureScope scope, string text, int caret, long revision) =>
        scope.Runspace.CommandTextRevision == revision &&
        caret == CommandBox.CaretIndex && caret == scope.Runspace.CommandCaretIndex &&
        text == CommandBox.Text && text == scope.Runspace.CommandText;

    private bool TryHandleCommandSignatureKey(KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
        {
            return false;
        }

        if (e.Key == Key.Escape && (_commandSignatureScope is not null || _methodOpeningSignature.IsPending))
        {
            DismissCommandSignatureHelp();
            e.Handled = true;
        }
        else if (e.Key is Key.PageUp or Key.PageDown && CommandSignaturePopup.IsOpen &&
            ReplSignatureCard.DataContext is CommandSignatureViewModel signature)
        {
            if (!signature.IsRefreshing)
            {
                signature.ShiftSelection(e.Key == Key.PageUp ? -1 : 1);
            }
            e.Handled = true;
        }

        return e.Handled;
    }

    private void UpdateCommandSignaturePlacement()
    {
        if (ReplSignatureCard.DataContext is not CommandSignatureViewModel || !CommandBox.IsFocused)
        {
            return;
        }

        if (TopLevel.GetTopLevel(CommandBox) is not { } topLevel ||
            CommandBox.TranslatePoint(default, topLevel) is not { } origin ||
            CommandBox.TranslatePoint(default, this) is not { } inWorkspace ||
            CommandBox.Bounds.Width <= 0 || CommandBox.Bounds.Height <= 0)
        {
            return;
        }

        var presenter = CommandBox.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
        var caretX = presenter?.TranslatePoint(presenter.TextLayout.HitTestTextPosition(CommandBox.CaretIndex).TopLeft, CommandBox)?.X;
        // Fit the card inside the center pane, not the full desktop window beside the inspector.
        var available = Math.Max(0, Bounds.Width - inWorkspace.X - 2);
        var width = Math.Min(480, available);
        var anchorX = Math.Clamp(caretX ?? 0, 0, Math.Max(0, Math.Min(CommandBox.Bounds.Width - 1, available - width)));
        var spaceBelow = topLevel.ClientSize.Height - origin.Y - CommandBox.Bounds.Height;
        CommandSignaturePopup.PlacementRect = new Rect(anchorX, 0, 1, CommandBox.Bounds.Height);
        CommandSignaturePopup.Width = width;
        CommandSignaturePopup.MaxHeight = Math.Clamp(Math.Max(origin.Y, spaceBelow), 0, 176);
        CommandSignaturePopup.IsOpen = width >= 180 && CommandSignaturePopup.MaxHeight >= 88;
    }

    private void DismissCommandSignatureHelp() => DismissCommandSignatureHelp(cancelOpening: true);

    private void DismissCommandSignatureHelp(bool cancelOpening)
    {
        if (cancelOpening)
        {
            _methodOpeningSignature.Cancel();
        }
        var scope = _commandSignatureScope;
        _commandSignatureScope = null;
        _commandSignatureAnchor = null;
        CancelCommandSignatureRequest();
        CommandSignaturePopup.IsOpen = false;
        ReplSignatureCard.DataContext = null;
        scope?.ViewModel.EndCommandSignatureHelp(scope.Runspace);
    }

    private void CancelCommandSignatureRequest()
    {
        var pending = _commandSignatureRequest;
        _commandSignatureRequest = null;
        pending?.Cancel();
    }

    private sealed record CommandSignatureScope(MainWindowViewModel ViewModel, RunspaceTabViewModel Runspace,
        DebugStopInfo? Stop, DebuggerCallStackFrameViewModel? Frame, long Revision);
}
