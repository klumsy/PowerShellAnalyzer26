namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class OwnedScriptDebuggerViewModel
{
    private Frame? _displayedSourceFrame;
    private CancellationTokenSource? _fullSourceRequest;

    public bool IsFullCapturedSource => SourceExcerpt?.IsFullSource == true;
    public bool CanToggleCapturedSource => CanResume && _fullSourceRequest is null && _invocation is not null &&
        _displayedSourceFrame is { Excerpt: not null } frame && frame.StopId == StopId;
    public string CapturedSourceAction => _fullSourceRequest is not null ? "Reading captured source" :
        IsFullCapturedSource ? "Show source excerpt" : "Show full captured source";

    private void BindCapturedSource(Frame? frame)
    {
        if (ReferenceEquals(_displayedSourceFrame, frame))
        {
            return;
        }

        var retired = _fullSourceRequest;
        _fullSourceRequest = null;
        _displayedSourceFrame = frame;
        SourceExcerpt = frame?.Excerpt;
        retired?.Cancel();
    }

    internal async Task<OwnedSourceExcerpt?> ToggleCapturedSourceAsync()
    {
        if (!CanToggleCapturedSource || _invocation is not { } invocation || _displayedSourceFrame is not { Excerpt: { } excerpt } frame)
        {
            return null;
        }

        if (IsFullCapturedSource)
        {
            SourceExcerpt = excerpt;
            Publish();
            return excerpt;
        }

        using var request = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        _fullSourceRequest = request;
        Publish();
        try
        {
            var captured = await invocation.ReadCapturedSourceAsync(frame.StopId, frame.Index, request.Token);
            var full = captured is null ? null : await Task.Run(() =>
                OwnedSourceExcerpt.FromFullCapture(captured.Text, excerpt.MarkedLine, excerpt.IsExecution,
                    excerpt.MarkedColumn ?? frame.Column, request.Token), request.Token);
            if (!IsCurrent())
            {
                return null;
            }

            if (full is null)
            {
                _notice = "The full captured source is unavailable or exceeds the view limits. The excerpt is still available.";
                return null;
            }

            SourceExcerpt = full;
            return full;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception error)
        {
            if (IsCurrent())
            {
                _notice = $"Could not show captured source: {error.Message}";
            }
            return null;
        }
        finally
        {
            if (ReferenceEquals(_fullSourceRequest, request))
            {
                _fullSourceRequest = null;
                if (!_closing)
                {
                    Publish();
                }
            }
        }

        bool IsCurrent() => !_closing && !request.IsCancellationRequested && !_actionPending && _phase == Phase.Paused &&
            StopId == frame.StopId && ReferenceEquals(_fullSourceRequest, request) &&
            ReferenceEquals(_displayedSourceFrame, frame) && ReferenceEquals(_invocation, invocation);
    }
}
