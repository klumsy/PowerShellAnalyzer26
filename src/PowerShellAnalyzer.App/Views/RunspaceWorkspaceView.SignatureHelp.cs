using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private CancellationTokenSource? _commandSignatureRequest;

    private async Task ShowCommandSignatureHelpAsync(MainWindowViewModel viewModel)
    {
        DismissCommandSignatureHelp();
        DismissCommandSuggestions();
        if (_trackedRunspace is not { } runspace ||
            !CommandBox.IsFocused || CommandBox.Text is not { Length: > 0 } text)
        {
            return;
        }

        var isPaused = runspace.IsDebuggerStopped;
        var stop = MainWindowViewModel.GetPausedSignatureStop(runspace);
        if (isPaused && stop is null)
        {
            viewModel.StatusText = "Signature help needs the active local debugger frame.";
            return;
        }
        if (!isPaused && runspace.IsBusy)
        {
            return;
        }

        var revision = runspace.DebuggerCommandContextVersion;
        var caret = CommandBox.CaretIndex;
        using var request = new CancellationTokenSource();
        _commandSignatureRequest = request;
        try
        {
            var help = await viewModel.GetSignatureHelpAsync(runspace, text, caret, stop, request.Token);
            if (request.IsCancellationRequested || !ReferenceEquals(_commandSignatureRequest, request) ||
                !ReferenceEquals(_viewModel, viewModel) || !ReferenceEquals(_trackedRunspace, runspace) ||
                runspace.IsDebuggerStopped != isPaused || !CommandBox.IsFocused ||
                (isPaused ? !ReferenceEquals(MainWindowViewModel.GetPausedSignatureStop(runspace), stop) ||
                    revision != runspace.DebuggerCommandContextVersion : runspace.IsBusy) ||
                caret != CommandBox.CaretIndex || !string.Equals(text, CommandBox.Text, StringComparison.Ordinal))
            {
                return;
            }

            if (help is { Signatures.Count: > 0 })
            {
                ReplSignatureCard.DataContext = new CommandSignatureViewModel(help);
                UpdateCommandSignaturePlacement();
            }
            else
            {
                viewModel.StatusText = isPaused ? "No loaded static signature at the caret." :
                    "No command signature is available at the caret.";
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            // The request no longer belongs to the current draft.
        }
        finally
        {
            if (ReferenceEquals(_commandSignatureRequest, request))
            {
                _commandSignatureRequest = null;
            }
        }
    }

    private bool TryHandleCommandSignatureKey(KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
        {
            return false;
        }

        if (e.Key == Key.Escape && (CommandSignaturePopup.IsOpen || _commandSignatureRequest is not null))
        {
            DismissCommandSignatureHelp();
            e.Handled = true;
        }
        else if (e.Key is Key.PageUp or Key.PageDown && CommandSignaturePopup.IsOpen &&
            ReplSignatureCard.DataContext is CommandSignatureViewModel signature)
        {
            signature.ShiftSelection(e.Key == Key.PageUp ? -1 : 1);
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
            CommandBox.Bounds.Width <= 0 || CommandBox.Bounds.Height <= 0)
        {
            return;
        }

        var presenter = CommandBox.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
        var caretX = presenter?.TranslatePoint(presenter.TextLayout.HitTestTextPosition(CommandBox.CaretIndex).TopLeft, CommandBox)?.X;
        var anchorX = Math.Clamp(caretX ?? 0, 0, Math.Max(0, CommandBox.Bounds.Width - 1));
        var spaceBelow = topLevel.ClientSize.Height - origin.Y - CommandBox.Bounds.Height;
        CommandSignaturePopup.PlacementRect = new Rect(anchorX, 0, 1, CommandBox.Bounds.Height);
        CommandSignaturePopup.Width = Math.Max(0, Math.Min(480, topLevel.ClientSize.Width - 12));
        CommandSignaturePopup.MaxHeight = Math.Clamp(Math.Max(origin.Y, spaceBelow), 0, 176);
        CommandSignaturePopup.IsOpen = CommandSignaturePopup.Width > 0 && CommandSignaturePopup.MaxHeight >= 88;
    }

    private void DismissCommandSignatureHelp()
    {
        var pending = _commandSignatureRequest;
        _commandSignatureRequest = null;
        pending?.Cancel();
        CommandSignaturePopup.IsOpen = false;
        ReplSignatureCard.DataContext = null;
    }
}
