using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class QuickWatchViewModel : ViewModelBase
{
    private readonly MainWindowViewModel _owner;
    private string _expression;
    private DebuggerWatchEntryViewModel? _result;
    private DebuggerWatchResult? _evaluated;
    private bool _dismissed;
    private long _revision;

    internal QuickWatchViewModel(
        MainWindowViewModel owner, RunspaceTabViewModel runspace, MainWindowViewModel.WatchContext context, string? expression)
    {
        _owner = owner;
        Runspace = runspace;
        Context = context;
        _expression = expression?.Trim() ?? string.Empty;
        EvaluateCommand = new AsyncRelayCommand(EvaluateAsync, CanEvaluate);
        EvaluateCommand.CanExecuteChanged += (_, _) => OnPropertyChanged(nameof(CanUseEvaluationAction));
        PinCommand = new RelayCommand(Pin, CanPin);
        Runspace.PropertyChanged += OnRunspacePropertyChanged;
    }

    internal RunspaceTabViewModel Runspace { get; }
    internal MainWindowViewModel.WatchContext Context { get; }
    internal WatchCompletionScope? CaptureCompletion() => IsCurrent ? _owner.CaptureWatchCompletion(this) : null;
    internal DebuggerWatchEntryViewModel? PinnedEntry { get; private set; }
    private bool IsCurrent => !_dismissed && Runspace.IsDebuggerStopped && Context.IsCurrent(Runspace);
    private RunspaceTabViewModel.ActiveWatchEvaluation? ActiveEvaluation =>
        Runspace.PausedWatchEvaluation is { } evaluation && ReferenceEquals(evaluation.Origin, this) ? evaluation : null;

    public string ScopeText => $"{Runspace.Name} | {Context.FrameDisplay}";
    public bool IsInterruptibleEvaluation => ActiveEvaluation is not null;
    private bool CanInterruptEvaluation => IsCurrent && IsInterruptibleEvaluation && Runspace.CanInterruptPausedWatch;
    public bool CanUseEvaluationAction => IsInterruptibleEvaluation ? CanInterruptEvaluation : EvaluateCommand.CanExecute(null);
    public string EvaluationAction => IsInterruptibleEvaluation ? "Cancel Eval" : "Evaluate";
    public string EvaluationActionHint => IsInterruptibleEvaluation
        ? "Cancel this evaluation without resuming the script."
        : "Evaluate this expression in the selected frame (Enter in the expression box).";
    public string EvaluationNotice => ActiveEvaluation switch
    {
        { InterruptAccepted: true } => "Cancellation requested. The script stays paused until evaluation returns.",
        { InterruptPending: true } => "Requesting cancellation...",
        { InterruptRejected: true } => "Couldn't interrupt this part of the evaluation. You can retry.",
        not null => "Evaluating in the selected frame. The script remains paused.",
        null => "Evaluate in the paused frame. Expressions can run code."
    };

    public IAsyncRelayCommand EvaluateCommand { get; }
    public IRelayCommand PinCommand { get; }

    public string Expression
    {
        get => _expression;
        set
        {
            if (SetProperty(ref _expression, value ?? string.Empty))
            {
                ClearEvaluation();
            }
        }
    }

    public DebuggerWatchEntryViewModel? Result
    {
        get => _result;
        private set => SetProperty(ref _result, value);
    }

    internal void Dismiss(DebuggerWatchEntryViewModel? pinnedEntry)
    {
        PinnedEntry = pinnedEntry;
        _dismissed = true;
        Runspace.PropertyChanged -= OnRunspacePropertyChanged;
        _ = _owner.InterruptQuickWatchAsync(this);
        ClearEvaluation();
    }

    internal Task InterruptEvaluationAsync() => CanInterruptEvaluation
        ? _owner.InterruptQuickWatchAsync(this) : Task.CompletedTask;

    private void OnRunspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RunspaceTabViewModel.CanInterruptPausedWatch))
        {
            OnPropertyChanged(nameof(IsInterruptibleEvaluation));
            OnPropertyChanged(nameof(EvaluationAction));
            OnPropertyChanged(nameof(EvaluationActionHint));
            OnPropertyChanged(nameof(EvaluationNotice));
            EvaluateCommand.NotifyCanExecuteChanged();
        }
        else if (e.PropertyName == nameof(RunspaceTabViewModel.PendingDebuggerCommand))
        {
            EvaluateCommand.NotifyCanExecuteChanged();
        }
    }

    private void ClearEvaluation()
    {
        _revision++;
        _evaluated = null;
        Result = null;
        EvaluateCommand.Cancel();
        EvaluateCommand.NotifyCanExecuteChanged();
        PinCommand.NotifyCanExecuteChanged();
    }

    private bool CanEvaluate() => IsCurrent && !Runspace.IsPausedWatchActive &&
        Runspace.PendingDebuggerCommand is null && !string.IsNullOrWhiteSpace(Expression);

    private async Task EvaluateAsync(CancellationToken cancellationToken)
    {
        if (!CanEvaluate())
        {
            return;
        }

        var revision = ++_revision;
        var expression = Expression.Trim();
        _evaluated = null;
        Result = new DebuggerWatchEntryViewModel(expression)
        {
            EvaluationState = DebuggerWatchEvaluationState.Evaluating,
            DisplayValue = "Evaluating..."
        };
        PinCommand.NotifyCanExecuteChanged();

        DebuggerWatchResult? evaluated;
        try
        {
            evaluated = await _owner.EvaluateQuickWatchAsync(this, expression, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (InvalidOperationException exception)
        {
            evaluated = new DebuggerWatchResult([], [exception.Message]);
        }

        if (!IsCurrent || revision != _revision || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        if (evaluated is null)
        {
            Result = null;
            return;
        }

        var result = new DebuggerWatchEntryViewModel(expression);
        MainWindowViewModel.ApplyWatchResult(Runspace, result, evaluated, Context);
        _evaluated = evaluated;
        Result = result;
        PinCommand.NotifyCanExecuteChanged();
    }

    private bool CanPin() => IsCurrent && _evaluated is not null &&
        Result?.EvaluationState is DebuggerWatchEvaluationState.Ready or DebuggerWatchEvaluationState.Empty;

    private void Pin()
    {
        if (CanPin() && _evaluated is { } result)
        {
            _owner.PinQuickWatch(this, result);
        }
    }
}
