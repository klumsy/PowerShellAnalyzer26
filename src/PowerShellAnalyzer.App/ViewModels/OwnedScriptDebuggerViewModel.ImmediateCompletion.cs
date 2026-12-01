using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class OwnedScriptDebuggerViewModel
{
    private CancellationTokenSource? _immediateCompletion;
    private ImmediateCompletionScope? _shownImmediateCompletion;
    private string? _immediateCompletionNotice;
    private CompletionSuggestionViewModel? _selectedImmediateSuggestion;

    public IReadOnlyList<CompletionSuggestionViewModel> ImmediateSuggestions { get; private set; } = [];
    public CompletionSuggestionViewModel? SelectedImmediateSuggestion
    {
        get => _selectedImmediateSuggestion;
        set => SetProperty(ref _selectedImmediateSuggestion, value);
    }

    internal bool HasImmediateCompletion => _immediateCompletion is not null || ImmediateSuggestions.Count != 0;

    internal async Task CompleteImmediateAsync(int caret)
    {
        if (_immediateCompletion is not null)
        {
            return;
        }
        DismissImmediateCompletion();
        if (!IsImmediatePaneOpen || !CanResume || string.IsNullOrWhiteSpace(ImmediateDraft) ||
            (uint)caret > (uint)ImmediateDraft.Length || GetWatchContext() is not { } context)
        {
            return;
        }

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        var scope = new ImmediateCompletionScope(context.Invocation, context.Frame, ImmediateDraft, _immediateDraftRevision, caret);
        _immediateCompletion = cancellation;
        _immediateCompletionNotice = "Finding completions. Esc cancels.";
        Publish();
        try
        {
            var rows = await scope.Invocation.CompleteConsoleAsync(scope.Frame.StopId, scope.Frame.Index, scope.Draft, caret, cancellation.Token);
            if (!cancellation.IsCancellationRequested && IsCurrentImmediateCompletion(scope))
            {
                ImmediateSuggestions = rows.Take(512)
                    .Where(row => !string.IsNullOrWhiteSpace(row.CompletionText) && !row.IsBlockedAtCaret(caret) &&
                        row.ReplacementIndex >= 0 && row.ReplacementIndex <= caret && row.ReplacementLength >= 0 &&
                        row.ReplacementLength <= scope.Draft.Length - row.ReplacementIndex)
                    .Select(row => new CompletionSuggestionViewModel(row)).ToArray();
                _shownImmediateCompletion = ImmediateSuggestions.Count > 0 ? scope : null;
                OnPropertyChanged(nameof(ImmediateSuggestions));
                SelectedImmediateSuggestion = ImmediateSuggestions.FirstOrDefault();
                _immediateCompletionNotice = ImmediateSuggestions.Count > 0 ? null : scope.Frame.IsActive
                    ? "No completions for this draft." : "Caller completion uses stored variables, members, and dictionary keys.";
            }
        }
        catch (Exception) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (IsCurrentImmediateCompletion(scope))
            {
                _immediateCompletionNotice = "PowerShell could not complete this draft.";
            }
        }
        finally
        {
            if (ReferenceEquals(_immediateCompletion, cancellation))
            {
                _immediateCompletion = null;
                if (cancellation.IsCancellationRequested)
                {
                    _immediateCompletionNotice = null;
                }
                if (!_closing)
                {
                    Publish();
                }
            }
        }
    }

    internal bool HasImmediateSuggestionsAt(int caret) => _shownImmediateCompletion is { } scope &&
        scope.Caret == caret && IsCurrentImmediateCompletion(scope) && ImmediateSuggestions.Count > 0;

    internal CommandTextEditResult? AcceptImmediateCompletion(int caret)
    {
        if (!HasImmediateSuggestionsAt(caret) || SelectedImmediateSuggestion is not { } suggestion ||
            !ImmediateSuggestions.Contains(suggestion))
        {
            return null;
        }

        var result = commandTextEdit.ApplyCompletion(ImmediateDraft, suggestion.Item, caret);
        DismissImmediateCompletion();
        if (result.Text.Length > OwnedDebuggerConsoleEvent.CommandLimit)
        {
            return null;
        }
        ImmediateDraft = result.Text;
        return result;
    }

    internal void DismissImmediateCompletion()
    {
        _immediateCompletion?.Cancel();
        _shownImmediateCompletion = null;
        _immediateCompletionNotice = _immediateCompletion is null ? null : "Waiting for completion to return.";
        if (ImmediateSuggestions.Count > 0)
        {
            ImmediateSuggestions = [];
            SelectedImmediateSuggestion = null;
            OnPropertyChanged(nameof(ImmediateSuggestions));
        }
        OnPropertyChanged(nameof(ImmediateNotice));
    }

    private bool IsCurrentImmediateCompletion(ImmediateCompletionScope scope) =>
        IsImmediatePaneOpen && GetWatchContext() is { } current &&
        ReferenceEquals(current.Invocation, scope.Invocation) && ReferenceEquals(current.Frame, scope.Frame) &&
        _immediateDraftRevision == scope.Revision;

    private sealed record ImmediateCompletionScope(IOwnedScriptDebugInvocation Invocation, Frame Frame, string Draft, long Revision, int Caret);
}
