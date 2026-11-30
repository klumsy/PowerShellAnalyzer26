using Avalonia.Threading;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private int _traceSourceRequest;

    internal async Task NavigateTraceSourceAsync(RunspaceTabViewModel runspace, TracepointHitViewModel capture)
    {
        if (!capture.CanNavigate || !ReferenceEquals(SelectedRunspace, runspace))
        {
            return;
        }

        var request = ++_traceSourceRequest;
        var originatingDocument = SelectedDocument;
        try
        {
            var text = FindDocumentForPath(capture.Path) is null
                ? await _workspaceFileService.ReadAllTextAsync(capture.Path).ConfigureAwait(false)
                : null;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!IsCurrent() || !ReferenceEquals(SelectedDocument, originatingDocument))
                {
                    return;
                }

                var document = FindDocumentForPath(capture.Path);
                if (document is null)
                {
                    if (text is null)
                    {
                        return;
                    }
                    document = CreateDocumentTab(Path.GetFileName(capture.Path), text, capture.Path);
                    Documents.Add(document);
                }

                var origin = CaptureSourceNavigationPoint();
                SelectedDocument = document;
                if (document.IsDirty)
                {
                    RecordSourceJump(origin, document, document.CaretOffset);
                    StatusText = "Trace source has unsaved edits; the caret was not moved.";
                    return;
                }

                MoveCaretToLine(document, capture.Line);
                RecordSourceJump(origin, document, document.CaretOffset);
                document.RevealDebuggerCaret();
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (IsCurrent())
                {
                    StatusText = $"Cannot open trace source: {error.Message}";
                }
            });
        }

        bool IsCurrent() => !_isDisposing && request == _traceSourceRequest && ReferenceEquals(SelectedRunspace, runspace)
            && runspace.IsTraceResultsMode && ReferenceEquals(runspace.SelectedTraceCapture, capture);
    }
}
