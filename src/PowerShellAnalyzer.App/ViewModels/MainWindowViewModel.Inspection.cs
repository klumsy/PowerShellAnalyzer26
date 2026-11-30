namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal void ReadLiveInspectorProperties()
    {
        if (SelectedRunspace is { HasDeferredInspectorReads: true, InspectionRequest: null,
                CurrentInspectorRawValue: { } value } runspace && (!runspace.IsBusy || runspace.IsDebuggerStopped))
        {
            UpdateInspectorFromValue(runspace, value, runspace.InspectorSourceOverride, force: true, evaluateDeferred: true);
        }
    }

    private void UpdateInspectorFromValue(RunspaceTabViewModel runspace, object value, string? sourceLabel = null,
        bool force = false, bool evaluateDeferred = false)
    {
        if (_isDisposing || runspace.IsWatchResumePending)
        {
            return;
        }

        var sameValue = ReferenceEquals(runspace.CurrentInspectorRawValue, value);
        if (!force && sameValue && (runspace.InspectionRequest is not null || runspace.CurrentInspectorSnapshot is not null))
        {
            if (sourceLabel is not null)
            {
                runspace.InspectorSourceOverride = sourceLabel;
                ApplyInspectorSourceMetadata(runspace);
            }
            return;
        }

        var selectedProperty = sameValue ? runspace.SelectedInspectorEntry?.Name : null;
        CancelInspectorInspection(runspace);
        if (!sameValue)
        {
            runspace.InspectorEvaluatesDeferred = false;
            runspace.CurrentInspectorSnapshot = null;
            RefreshInspectorPresentation(runspace);
        }

        runspace.CurrentInspectorRawValue = value;
        runspace.InspectorSourceOverride = sourceLabel;
        ApplyInspectorSourceMetadata(runspace);
        runspace.InspectionStatus = "Reading properties...";
        var stopAtRequest = runspace.CurrentDebuggerStop;
        var frameAtRequest = GetSelectedDebuggerFrameIndex(runspace);
        var previewOnly = runspace.IsBusy && stopAtRequest is null;
        var request = new CancellationTokenSource();
        runspace.InspectionRequest = request;
        _ = InspectAsync();

        async Task InspectAsync()
        {
            try
            {
                var snapshot = await runspace.Session.InspectObjectAsync(value, previewOnly, stopAtRequest, frameAtRequest,
                        request.Token, evaluateDeferred)
                    .ConfigureAwait(false);
                if (_isDisposing || request.IsCancellationRequested)
                {
                    return;
                }
                await _uiDispatcher.InvokeAsync(() =>
                {
                    if (!IsCurrent())
                    {
                        return;
                    }

                    runspace.InspectionStatus = snapshot switch
                    {
                        { IsPreview: true } when stopAtRequest is null => "Preview only while the pipeline is running.",
                        { IsPreview: true } => "Caller frame preview. Select the active frame to read live properties.",
                        { HasDeferredReads: true } => "Some reads can run code.",
                        _ => string.Empty
                    };
                    if (snapshot is not null)
                    {
                        runspace.InspectorEvaluatesDeferred = !snapshot.IsPreview && evaluateDeferred;
                        runspace.CurrentInspectorSnapshot = snapshot;
                        runspace.InspectorTypeName = snapshot.TypeName;
                        runspace.InspectorPreviewText = snapshot.DetailsText;
                        runspace.InspectorRawText = snapshot.RawText;
                        RefreshInspectorPresentation(runspace, selectedProperty);
                    }
                });
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
            }
            catch (Exception error)
            {
                if (!_isDisposing && !request.IsCancellationRequested)
                {
                    await _uiDispatcher.InvokeAsync(() =>
                    {
                        if (IsCurrent())
                        {
                            runspace.InspectionStatus = $"Could not read properties: {error.Message}";
                        }
                    });
                }
            }
            finally
            {
                // Stop/input switches already detach superseded requests.
                if (!_isDisposing && !request.IsCancellationRequested)
                {
                    await _uiDispatcher.InvokeAsync(() =>
                    {
                        if (ReferenceEquals(runspace.InspectionRequest, request))
                        {
                            runspace.InspectionRequest = null;
                        }
                    });
                }
                request.Dispose();
            }
        }

        bool IsCurrent() => !_isDisposing && !runspace.IsWatchResumePending &&
            ReferenceEquals(runspace.InspectionRequest, request) &&
            ReferenceEquals(runspace.CurrentDebuggerStop, stopAtRequest);
    }

    private static void CancelInspectorInspection(RunspaceTabViewModel runspace)
    {
        var previous = runspace.InspectionRequest;
        runspace.InspectionRequest = null;
        previous?.Cancel();
        runspace.InspectionStatus = string.Empty;
    }

    private void InvalidateDebuggerInspection(RunspaceTabViewModel runspace)
    {
        CancelInspectorInspection(runspace);
        if (runspace.InspectorSourceOverride is { } source &&
            (source.StartsWith("Debugger local ", StringComparison.Ordinal) || source.StartsWith("Watch ", StringComparison.Ordinal)))
        {
            runspace.CurrentInspectorRawValue = null;
            runspace.CurrentInspectorSnapshot = null;
            runspace.InspectorSourceOverride = null;
            RefreshInspectorPresentation(runspace);
        }
    }

    private void RefreshLiveInspectorPreview(RunspaceTabViewModel runspace)
    {
        if (runspace.CurrentInspectorRawValue is { } raw && runspace.CurrentInspectorSnapshot is not { IsPreview: false })
        {
            UpdateInspectorFromValue(runspace, raw, runspace.InspectorSourceOverride, force: true);
        }
    }
}
