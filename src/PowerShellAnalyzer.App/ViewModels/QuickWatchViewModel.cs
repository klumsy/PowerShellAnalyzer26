using CommunityToolkit.Mvvm.Input;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class QuickWatchViewModel : ViewModelBase
{
    private readonly Action<QuickWatchViewModel, DebuggerWatchResult> _pin;
    private string _expression;
    private DebuggerWatchEntryViewModel? _result;
    private DebuggerWatchResult? _evaluated;
    private bool _dismissed;
    private long _revision;

    internal QuickWatchViewModel(
        RunspaceTabViewModel runspace, MainWindowViewModel.WatchContext context, string? expression,
        Action<QuickWatchViewModel, DebuggerWatchResult> pin)
    {
        Runspace = runspace;
        Context = context;
        _expression = expression?.Trim() ?? string.Empty;
        _pin = pin;
        EvaluateCommand = new AsyncRelayCommand(EvaluateAsync, CanEvaluate);
        PinCommand = new RelayCommand(Pin, CanPin);
    }

    internal RunspaceTabViewModel Runspace { get; }
    internal MainWindowViewModel.WatchContext Context { get; }
    internal DebuggerWatchEntryViewModel? PinnedEntry { get; private set; }
    private bool IsCurrent => !_dismissed && Runspace.IsDebuggerStopped && Context.IsCurrent(Runspace);

    public string ScopeText => $"{Runspace.Name} | {Context.FrameDisplay}";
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
        ClearEvaluation();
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

    private bool CanEvaluate() => IsCurrent && !string.IsNullOrWhiteSpace(Expression);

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
            Runspace.InvalidateDebuggerCommandContext();
            evaluated = await Runspace.Session.TryEvaluatePausedWatchAsync(
                Context.StopId, expression, Context.FrameIndex, DebuggerWatchEvaluationMode.Explicit, cancellationToken);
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
            _pin(this, result);
        }
    }
}
