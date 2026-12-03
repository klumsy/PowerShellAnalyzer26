using System.Collections.ObjectModel;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class OwnedScriptDebuggerViewModel
{
    private const int WatchLimit = DebuggerWatchSet.MaxEntries;
    private WatchEvaluation? _watchEvaluation;
    private bool _watchBusy => _watchEvaluation is not null;
    private bool _isWatchPaneOpen;
    private long _watchFrameRevision;
    private string _watchExpression = string.Empty;
    private WatchRow? _selectedWatch;
    private WatchRow? _editingWatch;
    private string _watchAddDraft = string.Empty;
    private string? _watchEditError;
    private string? _watchSetNotice;

    public ObservableCollection<WatchRow> Watches { get; } = [];

    public bool IsWatchPaneOpen
    {
        get => _isWatchPaneOpen;
        set
        {
            if (SetProperty(ref _isWatchPaneOpen, value))
            {
                if (!value)
                {
                    CancelWatchEdit();
                }
                OnPropertyChanged(nameof(CanEvaluateAllWatches));
            }
        }
    }

    public string WatchExpression
    {
        get => _watchExpression;
        set
        {
            if (SetProperty(ref _watchExpression, value ?? string.Empty))
            {
                _watchEditError = null;
                OnPropertyChanged(nameof(CanSubmitWatchInput));
                OnPropertyChanged(nameof(WatchAvailability));
            }
        }
    }

    public WatchRow? SelectedWatch
    {
        get => _selectedWatch;
        set
        {
            if ((value is null || VisibleWatches.Contains(value)) && SetProperty(ref _selectedWatch, value))
            {
                CancelWatchEdit();
                NotifyWatchActions();
            }
        }
    }

    public bool IsEditingWatch => _editingWatch is not null;
    public string WatchInputActionLabel => IsEditingWatch ? "Apply" : "Add";
    public bool CanSubmitWatchInput => !_closing && WatchExpression.Trim().Length is > 0 and <= OwnedDebuggerWatchValue.ExpressionLimit &&
        (IsEditingWatch || Watches.Count < WatchLimit || Watches.Any(row => row.Expression == WatchExpression.Trim()));
    public bool HasSelectedWatch => SelectedWatch is not null;
    public bool CanEvaluateWatch => !IsEditingWatch && CanResume && SelectedWatch is { IsEnabled: true } && GetWatchContext() is not null;
    public bool CanEvaluateAllWatches => IsWatchPaneOpen && !IsEditingWatch && CanResume && PendingHostPrompt is null &&
        GetWatchContext() is not null && Watches.Any(static row => row.IsEnabled);
    public bool CanInterruptWatch => !_closing && _watchEvaluation is { InterruptPending: false, InterruptAccepted: false } evaluation &&
        StopId == evaluation.Context.Frame.StopId && ReferenceEquals(_invocation, evaluation.Context.Invocation);
    public bool CanInvokeWatchAction => CanEvaluateWatch || CanInterruptWatch;
    public string WatchActionLabel => _watchBusy ? "Cancel Eval" : "Eval";
    public string WatchActionName => _watchBusy ? "Cancel watch evaluation" : "Evaluate selected watch";
    public string WatchActionDescription => _watchEvaluation is { IsBatch: true } ?
        "Cancel the current evaluation and skip the remaining watches without resuming the script." :
        _watchBusy ? "Cancel the evaluation without resuming the script." :
        "Run the selected expression in this paused private frame. This can change state.";
    public string WatchPinLabel => SelectedWatch is { IsPinned: true } ? "Unpin" : "Pin";
    public string WatchAvailability => IsEditingWatch ? _watchEditError ?? "Enter applies. Esc cancels." :
        _watchEvaluation is { } evaluation ? evaluation.Notice : _watchSetNotice ??
        (SelectedWatch is { IsEnabled: false } ? "Disabled. Use the row menu to enable."
        : GetWatchContext() is null
        ? "Waiting for a verified frame. Pins keep values."
        : "Auto reads stored values. Eval runs code.");

    internal void AddWatch()
    {
        if (IsEditingWatch || !CanSubmitWatchInput)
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

        RevealAddedOrEditedWatch(row);
        WatchExpression = string.Empty;
        NotifyWatchActions();
    }

    internal bool BeginWatchEdit()
    {
        if (_closing || _watchBusy || !IsWatchPaneOpen || SelectedWatch is not { } row)
        {
            return false;
        }

        if (!IsEditingWatch)
        {
            _watchAddDraft = WatchExpression;
            _editingWatch = row;
            WatchExpression = row.Expression;
            NotifyWatchActions();
        }
        return true;
    }

    internal void SubmitWatchInput()
    {
        if (_editingWatch is not { } row)
        {
            AddWatch();
            return;
        }

        if (!CanSubmitWatchInput || !ReferenceEquals(SelectedWatch, row) || !Watches.Contains(row))
        {
            return;
        }

        var expression = WatchExpression.Trim();
        if (Watches.Any(other => !ReferenceEquals(other, row) && other.Expression == expression))
        {
            _watchEditError = "That expression is already in Watch.";
            OnPropertyChanged(nameof(WatchAvailability));
            return;
        }

        if (row.Expression != expression)
        {
            row.ReplaceExpression(expression);
            RefreshWatchRow(row, GetWatchContext());
        }
        CancelWatchEdit();
        RevealAddedOrEditedWatch(row);
    }

    internal void CancelWatchEdit()
    {
        if (!IsEditingWatch)
        {
            return;
        }

        _editingWatch = null;
        _watchEditError = null;
        WatchExpression = _watchAddDraft;
        _watchAddDraft = string.Empty;
        NotifyWatchActions();
    }

    internal bool CanWatchLocal(LocalCapture capture) => !_watchBusy && !IsWatchPaneOpen && capture.IsSameCapture(GetLocalCapture()) &&
        GetLocalWatchExpression(capture.Local.Name) is { } expression &&
        (Watches.Count < WatchLimit || FindLocalWatch(expression) is not null);

    internal WatchRow? WatchLocal(LocalCapture capture, bool pin)
    {
        if (!CanWatchLocal(capture) || GetLocalWatchExpression(capture.Local.Name) is not { } expression)
        {
            return null;
        }
        return PublishCapturedWatch(capture, expression, capture.Local.Value, FindLocalWatch(expression), pin,
            recordValue: capture.Local.CapturedVariable?.IsTypeOnly != true);
    }

    internal bool CanWatchLocalMember(LocalCapture capture, DebugCapturedLocalMember member) =>
        GetLocalMemberWatchExpression(capture, member) is { } expression &&
        (Watches.Count < WatchLimit || Watches.Any(row => row.Expression == expression));

    internal WatchRow? WatchLocalMember(LocalCapture capture, DebugCapturedLocalMember member, bool pin)
    {
        if (GetLocalMemberWatchExpression(capture, member) is not { } expression)
        {
            return null;
        }
        // Dictionary key case and spelling carry meaning. Do not merge different paths by display text.
        var row = Watches.FirstOrDefault(candidate => candidate.Expression == expression);
        return row is not null || Watches.Count < WatchLimit
            ? PublishCapturedWatch(capture, expression, member.Value, row, pin) : null;
    }

    private string? GetLocalMemberWatchExpression(LocalCapture capture, DebugCapturedLocalMember member)
    {
        if (_watchBusy || IsWatchPaneOpen || !capture.Frame.HasVerifiedLocalScope || !capture.IsSameCapture(GetLocalCapture()) ||
            capture.Local.Structure is not { } structure || member.WatchSuffix is not { Length: > 0 } suffix ||
            GetLocalWatchExpression(capture.Local.Name) is not { } root || !OwnsMember(structure.Members, member))
        {
            return null;
        }
        return root.Length + suffix.Length <= OwnedDebuggerWatchValue.ExpressionLimit ? root + suffix : null;

        static bool OwnsMember(IReadOnlyList<DebugCapturedLocalMember> members, DebugCapturedLocalMember expected) =>
            members.Any(current => ReferenceEquals(current, expected) || OwnsMember(current.Children, expected));
    }

    private WatchRow PublishCapturedWatch(LocalCapture capture, string expression, string value, WatchRow? row, bool pin,
        bool recordValue = true)
    {
        if (row is null)
        {
            row = new WatchRow(expression);
            Watches.Add(row);
        }

        if (row.IsEnabled)
        {
            // Use this exact capture, not a preceding read that is still in flight.
            row.RetireRead();
            ShowWatchCapture(row, value, "Captured", capture.Frame, recordValue);
        }
        if (pin && !row.IsPinned)
        {
            row.TogglePin();
        }

        IsWatchPaneOpen = true;
        RevealAddedOrEditedWatch(row);
        return row;
    }

    private WatchRow? FindLocalWatch(string expression) => Watches.FirstOrDefault(row =>
        string.Equals(row.Expression, expression, StringComparison.OrdinalIgnoreCase) ||
        (!expression.StartsWith("${", StringComparison.Ordinal) &&
            string.Equals(row.Expression, "${" + expression[1..] + "}", StringComparison.OrdinalIgnoreCase)));

    private static string? GetLocalWatchExpression(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Any(static c => c == ':' || char.IsControl(c)))
        {
            return null;
        }

        // Quote a literal variable name, never a provider or scoped variable path.
        var expression = name.All(static c => char.IsLetterOrDigit(c) || c == '_') ? "$" + name :
            "${" + name.Replace("`", "``").Replace("{", "`{").Replace("}", "`}") + "}";
        return expression.Length <= OwnedDebuggerWatchValue.ExpressionLimit ? expression : null;
    }

    internal void RemoveSelectedWatch()
    {
        if (SelectedWatch is not { } row)
        {
            return;
        }

        var position = Array.IndexOf(VisibleWatches.ToArray(), row);
        row.RetireRead();
        SelectedWatch = null;
        Watches.Remove(row);
        ProjectVisibleWatches();
        SelectedWatch = VisibleWatches.Count == 0 ? null : VisibleWatches[Math.Clamp(position, 0, VisibleWatches.Count - 1)];
    }

    internal void ToggleWatchPin()
    {
        if (SelectedWatch is { } row)
        {
            row.TogglePin();
            ProjectVisibleWatches();
        }
    }

    internal bool CanSetWatchEnabled(WatchRow row) => !_closing && !_watchBusy && IsWatchPaneOpen &&
        !IsEditingWatch && ReferenceEquals(SelectedWatch, row);

    internal void SetWatchEnabled(WatchRow row, bool enabled)
    {
        if (CanSetWatchEnabled(row) && row.IsEnabled != enabled)
        {
            row.SetEnabled(enabled);
            NotifyWatchActions();
        }
    }

    internal Task EvaluateWatchAsync() =>
        CanEvaluateWatch && SelectedWatch is { } row && GetWatchContext() is { } context
            ? EvaluateWatchRowsAsync(context, [row], isBatch: false) : Task.CompletedTask;

    internal Task EvaluateAllWatchesAsync() =>
        CanEvaluateAllWatches && GetWatchContext() is { } context
            ? EvaluateWatchRowsAsync(context, Watches.Where(static row => row.IsEnabled).ToArray(), isBatch: true)
            : Task.CompletedTask;

    private async Task EvaluateWatchRowsAsync(WatchContext context, WatchRow[] rows, bool isBatch)
    {
        var evaluation = _watchEvaluation = new WatchEvaluation(context, isBatch);
        try
        {
            for (var i = 0; i < rows.Length; i++)
            {
                if (evaluation.StopAfterCurrent || GetWatchContext() != context)
                {
                    break;
                }
                var row = rows[i];
                if (!row.IsEnabled || !Watches.Contains(row))
                {
                    continue;
                }

                // Reserve the stop for the entire batch, but expose only this native Eval's cancellation ID.
                evaluation.Id = Guid.NewGuid();
                evaluation.Notice = isBatch ? $"Evaluating watch {i + 1} of {rows.Length}..." : "Evaluating Watch...";
                row.SetEvaluating(true);
                try
                {
                    var read = ReadWatchAsync(row, context, DebuggerWatchEvaluationMode.Explicit, evaluation.Id);
                    Publish();
                    await read;
                }
                finally
                {
                    row.SetEvaluating(false);
                }
            }
        }
        finally
        {
            _watchEvaluation = null;
            if (!_closing)
            {
                Publish();
            }
        }
    }

    internal async Task InterruptWatchAsync()
    {
        if (!CanInterruptWatch || _watchEvaluation is not { } evaluation)
        {
            return;
        }

        evaluation.InterruptPending = true;
        evaluation.StopAfterCurrent = true;
        evaluation.Notice = "Requesting evaluation cancellation...";
        Publish();
        var accepted = false;
        try
        {
            accepted = await evaluation.Context.Invocation.TryInterruptWatchAsync(evaluation.Context.Frame.StopId, evaluation.Id);
        }
        catch (Exception)
        {
            // The invocation can retire after the button admits the request.
        }
        if (!_closing && ReferenceEquals(_watchEvaluation, evaluation))
        {
            evaluation.InterruptPending = false;
            evaluation.InterruptAccepted = accepted;
            evaluation.Notice = accepted ? "Cancellation requested. Waiting for Eval to return." :
                evaluation.IsBatch ? "Waiting for this Eval. Remaining watches will be skipped." :
                    "This part of Eval cannot be interrupted.";
            Publish();
        }
    }

    private void RefreshWatchFrame()
    {
        ++_watchFrameRevision;
        var context = GetWatchContext();
        if (_watchEvaluation is { IsBatch: true, StopAfterCurrent: false } batch)
        {
            batch.Notice = "Frame changed. Waiting for this Eval to return.";
        }
        foreach (var row in Watches)
        {
            RefreshWatchRow(row, context);
        }
        NotifyWatchActions();
    }

    private void RefreshWatchRow(WatchRow row, WatchContext? context)
    {
        row.RetireRead();
        if (!row.IsEnabled)
        {
            return;
        }

        row.ShowUnavailable(context is null ? "No frame" : "Reading...");
        if (context is { } capture)
        {
            _ = ReadWatchAsync(row, capture, DebuggerWatchEvaluationMode.Automatic);
        }
    }

    private async Task ReadWatchAsync(WatchRow row, WatchContext context, DebuggerWatchEvaluationMode mode, Guid evaluationId = default)
    {
        using var passiveRead = mode == DebuggerWatchEvaluationMode.Automatic
            ? CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token) : null;
        row.RetireRead();
        row.PassiveRead = passiveRead;
        var version = row.Version;
        var token = passiveRead?.Token ?? _shutdown.Token;
        OwnedDebuggerWatchValue? result;
        try
        {
            result = await context.Invocation.TryReadWatchAsync(context.Frame.StopId, context.Frame.Index, row.Expression, mode, token, evaluationId);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception)
        {
            result = new OwnedDebuggerWatchValue("The Watch could not be read.", OwnedDebuggerWatchValueKind.Error);
        }
        finally
        {
            if (passiveRead is not null && ReferenceEquals(row.PassiveRead, passiveRead))
            {
                row.PassiveRead = null;
            }
        }

        if (row.IsEnabled && row.Version == version && Watches.Contains(row) && GetWatchContext() == context)
        {
            if (result is { Kind: OwnedDebuggerWatchValueKind.Value } value)
            {
                ShowWatchCapture(row, value.Text, mode == DebuggerWatchEvaluationMode.Explicit ? "Evaluated" : "Stored", context.Frame);
            }
            else
            {
                row.ShowUnavailable(result?.Kind switch
                {
                    OwnedDebuggerWatchValueKind.Error => "Error",
                    OwnedDebuggerWatchValueKind.Canceled => "Canceled",
                    null => "Unavailable",
                    _ => "Manual only"
                }, result?.Text);
            }
        }
    }

    private WatchContext? GetWatchContext() =>
        !_closing && _phase == Phase.Paused &&
        (SelectedFrame ?? ActiveFrame) is { HasVerifiedLocalScope: true } frame && frame.StopId == StopId && _invocation is { } invocation
            ? new(invocation, frame, _watchFrameRevision) : null;

    private void ShowWatchCapture(WatchRow row, string value, string source, Frame frame, bool recordValue = true)
    {
        if (recordValue)
            row.History.Record(_launchGeneration, frame.StopId, frame.Index, $"#{frame.Index}  {frame.Location}", source,
                value, CaptureCurrentDebuggerSnapshot());
        row.ShowCapture(value, source, frame);
    }

    private WatchRow? SelectedWatchForCapture => !_closing && IsWatchPaneOpen && !IsEditingWatch &&
        SelectedWatch is { } row && Watches.Contains(row) ? row : null;

    internal WatchValueCapture? CaptureSelectedWatchValue() => SelectedWatchForCapture?.CaptureValue(_watchFrameRevision);

    internal bool OwnsWatchValueCapture(WatchValueCapture capture) => ReferenceEquals(SelectedWatchForCapture, capture.Row) &&
        capture.FrameRevision == _watchFrameRevision && capture.DisplayRevision == capture.Row.DisplayRevision;

    private void NotifyWatchActions()
    {
        _watchSetNotice = null;
        OnPropertyChanged(nameof(IsEditingWatch));
        OnPropertyChanged(nameof(WatchInputActionLabel));
        OnPropertyChanged(nameof(CanSubmitWatchInput));
        OnPropertyChanged(nameof(HasSelectedWatch));
        OnPropertyChanged(nameof(CanEvaluateWatch));
        OnPropertyChanged(nameof(CanEvaluateAllWatches));
        OnPropertyChanged(nameof(CanInvokeWatchAction));
        OnPropertyChanged(nameof(WatchPinLabel));
        OnPropertyChanged(nameof(WatchAvailability));
    }

    private readonly record struct WatchContext(IOwnedScriptDebugInvocation Invocation, Frame Frame, long Revision);

    private sealed class WatchEvaluation(WatchContext context, bool isBatch)
    {
        public WatchContext Context { get; } = context;
        public Guid Id { get; set; }
        public bool IsBatch { get; } = isBatch;
        public bool StopAfterCurrent { get; set; }
        public bool InterruptPending { get; set; }
        public bool InterruptAccepted { get; set; }
        public string Notice { get; set; } = "Evaluating Watch...";
    }

    internal sealed record WatchValueCapture(WatchRow Row, long FrameRevision, long DisplayRevision,
        string Caption, string Expression, string? Source, string Text, string? Notice)
    {
        public bool HasSource => !string.IsNullOrEmpty(Source);
        public bool HasNotice => !string.IsNullOrEmpty(Notice);
    }

    public sealed class WatchRow(string expression) : ViewModelBase
    {
        private string? _lastCapture;
        private string? _currentCapture;
        private string? _message;
        private string _state = string.Empty;
        private string? _captureFrame;
        private bool _isEvaluating;

        public string Expression { get; private set; } = expression;
        public bool IsPinned { get; private set; }
        public bool IsEnabled { get; private set; } = true;
        private bool HasRetainedCapture => _currentCapture is null && (IsPinned || !IsEnabled) && _lastCapture is not null;
        public string State => !IsEnabled ? "Disabled" : _isEvaluating ? "Evaluating" :
            HasRetainedCapture && _state != "Canceled" ? "Last value" : _state;
        public string Value => _currentCapture ?? (HasRetainedCapture ? _lastCapture : null) ?? _message ?? string.Empty;
        public string ValuePreview => Value.Replace('\r', ' ').Replace('\n', ' ');
        public string Details => HasRetainedCapture
            ? $"Last value from {_captureFrame}: {_lastCapture}\n{_state}: {_message}"
            : _currentCapture is not null ? $"{_state}, {_captureFrame}: {Value}" : $"{_state}: {Value}";
        internal long Version { get; private set; }
        internal CancellationTokenSource? PassiveRead { get; set; }
        internal long DisplayRevision { get; private set; }
        internal DebuggerWatchHistory History { get; } = new();

        internal WatchValueCapture? CaptureValue(long frameRevision) => _currentCapture is { } current
            ? new(this, frameRevision, DisplayRevision, "Captured Watch Value", Expression, $"{_state} in {_captureFrame}", current, null)
            : HasRetainedCapture && _lastCapture is { } last
                ? new(this, frameRevision, DisplayRevision, IsEnabled ? "Last Captured Watch Value" : "Frozen Watch Value", Expression,
                    $"Retained from {_captureFrame}", last, _message is { Length: > 0 } ? $"{_state}: {_message}" : _state)
                : _message is { Length: > 0 } message
                    ? new(this, frameRevision, DisplayRevision, _state == "Error" ? "Watch Error" : "Watch Details",
                        Expression, null, message, null)
                    : null;

        internal void ReplaceExpression(string expression)
        {
            RetireRead();
            Expression = expression;
            _lastCapture = _captureFrame = null;
            History.Clear();
            ShowUnavailable(IsEnabled ? "Reading..." : "Disabled");
            OnPropertyChanged(nameof(Expression));
        }

        internal void SetEnabled(bool enabled)
        {
            RetireRead();
            IsEnabled = enabled;
            ShowUnavailable(enabled ? "Deferred" : "Disabled");
            OnPropertyChanged(nameof(IsEnabled));
        }

        internal void SetEvaluating(bool value) => SetProperty(ref _isEvaluating, value, nameof(State));

        internal void RetireRead()
        {
            ++Version;
            var read = PassiveRead;
            PassiveRead = null;
            read?.Cancel();
        }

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
            NotifyDisplay();
            OnPropertyChanged(nameof(IsPinned));
        }

        private void NotifyDisplay()
        {
            ++DisplayRevision;
            OnPropertyChanged(nameof(State));
            OnPropertyChanged(nameof(Value));
            OnPropertyChanged(nameof(ValuePreview));
            OnPropertyChanged(nameof(Details));
        }
    }
}
