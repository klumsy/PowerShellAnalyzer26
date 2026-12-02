using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private CancellationTokenSource? _documentMapRequest;
    private bool _showDocumentMap;
    private IReadOnlyList<DocumentMapRow> _documentMapRows = [];
    private DocumentMapRow? _activeDocumentMapRow;
    private string _documentMapStatus = "";

    public bool ShowDocumentMap
    {
        get => _showDocumentMap;
        set
        {
            if (SetProperty(ref _showDocumentMap, value))
                QueueDocumentMap();
        }
    }

    public IReadOnlyList<DocumentMapRow> DocumentMapRows => _documentMapRows;
    public string DocumentMapStatus => _documentMapStatus;

    private void OnDocumentMapSourceChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(DocumentTabViewModel.Text) or nameof(DocumentTabViewModel.SourcePath))
            QueueDocumentMap();
        else if (args.PropertyName == nameof(DocumentTabViewModel.CaretOffset))
            UpdateDocumentMapCaret();
    }

    private void QueueDocumentMap()
    {
        _documentMapRequest?.Cancel();
        _documentMapRequest = null;
        _activeDocumentMapRow = null;
        SetProperty(ref _documentMapRows, [], nameof(DocumentMapRows));
        if (_isDisposing || !ShowDocumentMap || !IsFileExplorerVisible)
            return;
        if (SelectedDocument is not { } document)
        {
            SetProperty(ref _documentMapStatus, "Open a PowerShell script to see its outline.", nameof(DocumentMapStatus));
            return;
        }

        SetProperty(ref _documentMapStatus, "Reading outline...", nameof(DocumentMapStatus));
        var request = new CancellationTokenSource();
        _documentMapRequest = request;
        _ = LoadDocumentMapAsync(document, document.TextRevision, document.SourcePathRevision, document.SourcePath, document.Text, request);
    }

    private async Task LoadDocumentMapAsync(DocumentTabViewModel document, long revision, long pathRevision,
        string? path, string source, CancellationTokenSource request)
    {
        try
        {
            await Task.Delay(160, request.Token).ConfigureAwait(false);
            var snapshot = await _workspaceSymbolIndex.BuildDocumentMapAsync(path, source, request.Token).ConfigureAwait(false);
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (!ReferenceEquals(request, _documentMapRequest) || _isDisposing || !ReferenceEquals(SelectedDocument, document) ||
                    document.TextRevision != revision || document.SourcePathRevision != pathRevision)
                    return;

                SetProperty(ref _documentMapRows, snapshot.Entries.Select(entry => new DocumentMapRow(entry)).ToArray(), nameof(DocumentMapRows));
                SetProperty(ref _documentMapStatus, snapshot.Notice ?? _documentMapRows.Count switch
                {
                    0 => "No outline symbols in this document.",
                    1 => "1 symbol",
                    var count => $"{count:N0} symbols"
                }, nameof(DocumentMapStatus));
                UpdateDocumentMapCaret();
            });
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (ReferenceEquals(request, _documentMapRequest))
                    _documentMapRequest = null;
                request.Dispose();
            });
        }
    }

    private void UpdateDocumentMapCaret()
    {
        if (!ShowDocumentMap || !IsFileExplorerVisible || SelectedDocument is not { } document)
            return;
        var offset = document.CaretOffset;
        var match = _documentMapRows.LastOrDefault(row => offset >= row.Symbol.ScopeStart && offset < row.Symbol.ScopeEnd);
        if (ReferenceEquals(match, _activeDocumentMapRow))
            return;
        if (_activeDocumentMapRow is not null)
            _activeDocumentMapRow.IsCurrent = false;
        _activeDocumentMapRow = match;
        if (match is not null)
            match.IsCurrent = true;
    }

    internal bool NavigateToDocumentMapRow(DocumentMapRow row)
    {
        if (_isDisposing || !ShowDocumentMap || !IsFileExplorerVisible || SelectedDocument is not { } document ||
            !_documentMapRows.Contains(row))
            return false;
        var origin = CaptureSourceNavigationPoint();
        document.CaretOffset = row.Symbol.Offset;
        document.CaretLine = row.Symbol.Line;
        document.CaretColumn = row.Symbol.Column;
        RecordSourceJump(origin, document, row.Symbol.Offset);
        SourceNavigationRequested?.Invoke(new(document, row.Symbol.Offset));
        return true;
    }
}

public sealed class DocumentMapRow(DocumentMapEntry entry) : ObservableObject
{
    private bool _isCurrent;
    internal SourceSymbol Symbol { get; } = entry.Symbol;
    public string Name => Symbol.Name;
    public int Indent => 5 + 9 * Math.Min(entry.Depth, 4);
    public string Location => $"{Symbol.Line}";
    public string AccessibleLabel => $"{Symbol.DisplayName}, {Symbol.Kind}, line {Symbol.Line}";
    public string KindMarker => Symbol.Kind switch
    {
        SourceSymbolKind.Region => "#",
        SourceSymbolKind.Function => "F",
        SourceSymbolKind.Filter => "f",
        SourceSymbolKind.Class => "C",
        SourceSymbolKind.Enum => "E",
        SourceSymbolKind.Method => "M",
        _ => "?"
    };

    public bool IsCurrent
    {
        get => _isCurrent;
        internal set => SetProperty(ref _isCurrent, value);
    }
}
