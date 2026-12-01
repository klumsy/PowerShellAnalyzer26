using System.Text;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class OwnedScriptDebuggerViewModel
{
    private readonly StringBuilder _immediateTranscript = new();
    private bool _isImmediatePaneOpen;
    private string _immediateDraft = string.Empty;
    private long _immediateDraftRevision;
    private string? _immediateNotice;
    private ImmediateEvaluation? _immediateEvaluation;

    public bool IsImmediatePaneOpen
    {
        get => _isImmediatePaneOpen;
        set
        {
            if (SetProperty(ref _isImmediatePaneOpen, value))
            {
                if (value)
                {
                    IsTracePaneOpen = false;
                }
                else
                {
                    DismissImmediateCompletion();
                }
                OnPropertyChanged(nameof(IsOutputPaneOpen));
                OnPropertyChanged(nameof(CanUseImmediateAction));
            }
        }
    }

    public bool IsOutputPaneOpen => !IsImmediatePaneOpen && !IsTracePaneOpen;
    public string ImmediateTranscript { get; private set; } = string.Empty;
    public string ImmediateDraft
    {
        get => _immediateDraft;
        set
        {
            if (SetProperty(ref _immediateDraft, value ?? string.Empty))
            {
                _immediateDraftRevision++;
                DismissImmediateCompletion();
                OnPropertyChanged(nameof(CanUseImmediateAction));
            }
        }
    }

    public string ImmediateScope => _immediateEvaluation is { } evaluation
        ? $"Evaluating {evaluation.Frame.FrameLabel}"
        : GetWatchContext() is { } context ? context.Frame.FrameLabel : "Select a verified paused frame";
    public string ImmediateNotice => _immediateCompletionNotice ?? _immediateNotice ?? "Enter evaluates. Ctrl+Space completes.";
    public string ImmediateActionLabel => _immediateEvaluation is null ? "Eval" : "Cancel Eval";
    public bool CanUseImmediateAction => IsImmediatePaneOpen && (CanEvaluateImmediate || CanCancelImmediate);

    private bool CanEvaluateImmediate => CanResume && PendingHostPrompt is null && GetWatchContext() is not null &&
        ImmediateDraft.Trim().Length is > 0 and <= OwnedDebuggerConsoleEvent.CommandLimit;

    internal bool CanCancelImmediate => !_closing && _immediateEvaluation is { InterruptPending: false, InterruptAccepted: false } evaluation &&
        ReferenceEquals(evaluation.Invocation, _invocation) && evaluation.Request.StopId == StopId;

    internal async Task EvaluateImmediateAsync()
    {
        if (!IsImmediatePaneOpen || !CanEvaluateImmediate || GetWatchContext() is not { } context)
        {
            return;
        }

        var request = new DebuggerConsoleRequest(Guid.NewGuid(), context.Frame.StopId, context.Frame.Index, ImmediateDraft.Trim());
        DismissImmediateCompletion();
        var evaluation = _immediateEvaluation = new(context.Invocation, context.Frame, request, _immediateDraftRevision);
        _immediateNotice = "Evaluating in the selected frame. The script remains paused.";
        Publish();
        try
        {
            if (await context.Invocation.TryEvaluateConsoleAsync(request, _shutdown.Token))
            {
                // The engine can return before the UI has applied the last transcript event.
                await evaluation.Applied.Task.WaitAsync(_shutdown.Token);
            }
            else if (IsCurrent(evaluation))
            {
                _immediateNotice = "This frame or stop could not start the evaluation. The draft was kept.";
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (IsCurrent(evaluation))
            {
                _immediateNotice = "The private debugger could not evaluate this command.";
            }
        }
        finally
        {
            if (ReferenceEquals(_immediateEvaluation, evaluation))
            {
                _immediateEvaluation = null;
                if (!_closing)
                {
                    if (evaluation.Started)
                    {
                        RefreshWatchFrame();
                    }
                    Publish();
                }
            }
        }
    }

    internal async Task CancelImmediateAsync()
    {
        if (!CanCancelImmediate || _immediateEvaluation is not { } evaluation)
        {
            return;
        }

        evaluation.InterruptPending = true;
        _immediateNotice = "Requesting cancellation...";
        Publish();
        var accepted = false;
        try
        {
            accepted = await evaluation.Invocation.TryInterruptConsoleAsync(evaluation.Request.StopId, evaluation.Request.SubmissionId);
        }
        catch (Exception)
        {
            // The captured stop may retire before the worker accepts cancellation.
        }
        if (IsCurrent(evaluation) && !evaluation.Applied.Task.IsCompleted)
        {
            evaluation.InterruptPending = false;
            evaluation.InterruptAccepted = accepted;
            _immediateNotice = accepted ? "Waiting for evaluation to return. The script is still paused." :
                "Could not interrupt this part of the evaluation.";
            Publish();
        }
    }

    private void ApplyImmediateEvent(OwnedDebuggerConsoleEvent item)
    {
        if (_immediateEvaluation is not { } evaluation || !IsCurrent(evaluation) ||
            item.SubmissionId != evaluation.Request.SubmissionId || item.StopId != evaluation.Request.StopId)
        {
            return;
        }

        switch (item.Kind)
        {
            case OwnedDebuggerConsoleEventKind.Started:
                evaluation.Started = true;
                AppendImmediate($"[{evaluation.Frame.FrameLabel}] > {evaluation.Request.CommandText}\n");
                if (evaluation.DraftRevision == _immediateDraftRevision)
                {
                    ImmediateDraft = string.Empty;
                }
                break;
            case OwnedDebuggerConsoleEventKind.Text:
                AppendImmediate(item.Text);
                break;
            case OwnedDebuggerConsoleEventKind.Clear:
                _immediateTranscript.Clear();
                ImmediateTranscript = string.Empty;
                break;
            case OwnedDebuggerConsoleEventKind.Completed:
            case OwnedDebuggerConsoleEventKind.Canceled:
                var canceled = item.Kind == OwnedDebuggerConsoleEventKind.Canceled;
                _immediateNotice = canceled ? "Evaluation canceled. The script is still paused." : "Ready for the next evaluation.";
                AppendImmediate(canceled ? "\n[Evaluation canceled]\n" : "\n");
                evaluation.Applied.TrySetResult();
                break;
        }
    }

    private void AppendImmediate(string text)
    {
        _immediateTranscript.Append(text);
        if (_immediateTranscript.Length > LogLimit)
        {
            _immediateTranscript.Remove(0, _immediateTranscript.Length - LogLimit);
        }
        ImmediateTranscript = _immediateTranscript.ToString();
    }

    private bool IsCurrent(ImmediateEvaluation evaluation) => !_closing &&
        ReferenceEquals(_immediateEvaluation, evaluation) && ReferenceEquals(_invocation, evaluation.Invocation) &&
        StopId == evaluation.Request.StopId;

    private void RetireImmediate()
    {
        DismissImmediateCompletion();
        _immediateEvaluation?.Applied.TrySetResult();
        _immediateEvaluation = null;
        _immediateNotice = null;
    }

    private sealed record ImmediateEvaluation(IOwnedScriptDebugInvocation Invocation, Frame Frame,
        DebuggerConsoleRequest Request, long DraftRevision)
    {
        public bool Started { get; set; }
        public bool InterruptPending { get; set; }
        public bool InterruptAccepted { get; set; }
        public TaskCompletionSource Applied { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
