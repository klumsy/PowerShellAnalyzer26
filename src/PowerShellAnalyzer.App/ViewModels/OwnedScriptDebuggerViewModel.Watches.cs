using System.Collections.ObjectModel;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class OwnedScriptDebuggerViewModel
{
    private const int WatchLimit = 32;
    private bool _watchBusy;
    private bool _isWatchPaneOpen;
    private long _watchFrameRevision;
    private string _watchExpression = string.Empty;
    private WatchRow? _selectedWatch;

    public ObservableCollection<WatchRow> Watches { get; } = [];

    public bool IsWatchPaneOpen
    {
        get => _isWatchPaneOpen;
        set => SetProperty(ref _isWatchPaneOpen, value);
    }

    public string WatchExpression
    {
        get => _watchExpression;
        set
        {
            if (SetProperty(ref _watchExpression, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(CanAddWatch));
            }
        }
    }

    public WatchRow? SelectedWatch
    {
        get => _selectedWatch;
        set
        {
            if ((value is null || Watches.Contains(value)) && SetProperty(ref _selectedWatch, value))
            {
                NotifyWatchActions();
            }
        }
    }

    public bool CanAddWatch => !_closing && WatchExpression.Trim().Length is > 0 and <= OwnedDebuggerWatchValue.ExpressionLimit &&
        (Watches.Count < WatchLimit || Watches.Any(row => row.Expression == WatchExpression.Trim()));
    public bool HasSelectedWatch => SelectedWatch is not null;
    public bool CanEvaluateWatch => CanResume && SelectedWatch is not null && GetWatchContext() is not null;
    public string WatchPinLabel => SelectedWatch is { IsPinned: true } ? "Unpin" : "Pin";
    public string WatchAvailability => _watchBusy ? "Evaluating Watch..." : GetWatchContext() is null
        ? "Waiting for a verified frame. Pins keep values."
        : "Auto reads stored values. Eval runs code.";

    internal void AddWatch()
    {
        if (!CanAddWatch)
        {
            return;
        }

        var expression = WatchExpression.Trim();
        var row = Watches.FirstOrDefault(watch => watch.Expression == expression);
        if (row is null)
        {
            row = new WatchRow(expression);
            Watches.Add(row);
            RefreshWatchRow(row, GetWatchContext());
        }

        SelectedWatch = row;
        WatchExpression = string.Empty;
        NotifyWatchActions();
    }

    internal void RemoveSelectedWatch()
    {
        if (SelectedWatch is not { } row)
        {
            return;
        }

        var position = Watches.IndexOf(row);
        SelectedWatch = null;
        Watches.Remove(row);
        SelectedWatch = Watches.Count == 0 ? null : Watches[Math.Min(position, Watches.Count - 1)];
        NotifyWatchActions();
    }

    internal void ToggleWatchPin()
    {
        if (SelectedWatch is { } row)
        {
            row.TogglePin();
            NotifyWatchActions();
        }
    }

    internal async Task EvaluateWatchAsync()
    {
        if (!CanEvaluateWatch || SelectedWatch is not { } row || GetWatchContext() is not { } context)
        {
            return;
        }

        _watchBusy = true;
        Publish();
        try
        {
            await ReadWatchAsync(row, context, DebuggerWatchEvaluationMode.Explicit);
        }
        finally
        {
            _watchBusy = false;
            if (!_closing)
            {
                Publish();
            }
        }
    }

    private void RefreshWatchFrame()
    {
        ++_watchFrameRevision;
        var context = GetWatchContext();
        foreach (var row in Watches)
        {
            RefreshWatchRow(row, context);
        }
        NotifyWatchActions();
    }

    private void RefreshWatchRow(WatchRow row, WatchContext? context)
    {
        row.ShowUnavailable(context is null ? "No frame" : "Reading...");
        if (context is { } capture)
        {
            _ = ReadWatchAsync(row, capture, DebuggerWatchEvaluationMode.Automatic);
        }
    }

    private async Task ReadWatchAsync(WatchRow row, WatchContext context, DebuggerWatchEvaluationMode mode)
    {
        var version = ++row.Version;
        var token = _shutdown.Token;
        OwnedDebuggerWatchValue? result;
        try
        {
            result = await context.Invocation.TryReadWatchAsync(context.Frame.StopId, context.Frame.Index, row.Expression, mode, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception)
        {
            result = new OwnedDebuggerWatchValue("The Watch could not be read.", OwnedDebuggerWatchValueKind.Error);
        }

        if (row.Version == version && Watches.Contains(row) && GetWatchContext() == context)
        {
            if (result is { Kind: OwnedDebuggerWatchValueKind.Value } value)
            {
                row.ShowCapture(value.Text, mode == DebuggerWatchEvaluationMode.Explicit ? "Evaluated" : "Stored", context.Frame);
            }
            else
            {
                row.ShowUnavailable(result?.Kind == OwnedDebuggerWatchValueKind.Error ? "Error" :
                    result is null ? "Unavailable" : "Manual only", result?.Text);
            }
        }
    }

    private WatchContext? GetWatchContext() =>
        !_closing && _phase == Phase.Paused &&
        (SelectedFrame ?? ActiveFrame) is { HasVerifiedLocalScope: true } frame && frame.StopId == StopId && _invocation is { } invocation
            ? new(invocation, frame, _watchFrameRevision) : null;

    private void NotifyWatchActions()
    {
        OnPropertyChanged(nameof(CanAddWatch));
        OnPropertyChanged(nameof(HasSelectedWatch));
        OnPropertyChanged(nameof(CanEvaluateWatch));
        OnPropertyChanged(nameof(WatchPinLabel));
        OnPropertyChanged(nameof(WatchAvailability));
    }

    private readonly record struct WatchContext(IOwnedScriptDebugInvocation Invocation, Frame Frame, long Revision);

    public sealed class WatchRow(string expression) : ViewModelBase
    {
        private string? _lastCapture;
        private string? _currentCapture;
        private string? _message;
        private string _state = string.Empty;
        private string? _captureFrame;

        public string Expression { get; } = expression;
        public bool IsPinned { get; private set; }
        public string State => _currentCapture is null && IsPinned && _lastCapture is not null ? "Last value" : _state;
        public string Value => _currentCapture ?? (IsPinned ? _lastCapture : null) ?? _message ?? string.Empty;
        public string ValuePreview => Value.Replace('\r', ' ').Replace('\n', ' ');
        public string Details => _currentCapture is null && IsPinned && _lastCapture is not null
            ? $"Last value from {_captureFrame}: {_lastCapture}\n{_state}: {_message}"
            : _currentCapture is not null ? $"{_state}, {_captureFrame}: {Value}" : $"{_state}: {Value}";
        internal long Version { get; set; }

        internal void ShowCapture(string capture, string state, Frame frame)
        {
            _currentCapture = _lastCapture = capture;
            _state = state;
            _captureFrame = $"frame #{frame.Index} ({frame.Location}), stop {frame.StopId}";
            _message = null;
            NotifyDisplay();
        }

        internal void ShowUnavailable(string state, string? message = null)
        {
            _state = state;
            _message = message;
            _currentCapture = null;
            NotifyDisplay();
        }

        internal void TogglePin()
        {
            IsPinned = !IsPinned;
            OnPropertyChanged(nameof(IsPinned));
            NotifyDisplay();
        }

        private void NotifyDisplay()
        {
            OnPropertyChanged(nameof(State));
            OnPropertyChanged(nameof(Value));
            OnPropertyChanged(nameof(ValuePreview));
            OnPropertyChanged(nameof(Details));
        }
    }
}
