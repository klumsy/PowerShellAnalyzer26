using System.Collections.Specialized;
using System.ComponentModel;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private static readonly TimeSpan AutoParseDelay = TimeSpan.FromMilliseconds(350);
    private readonly IScriptParseService _scriptParseService;
    private readonly Dictionary<DocumentTabViewModel, ParseRequest?> _documentParses = [];
    private bool _autoParse = true;

    internal Task<RunnableRegionAnalysis> PlanRunnableRegionAsync(string source, ScriptSelectionRange selection) =>
        _scriptParseService.PlanRunnableRegionAsync(source, selection);

    internal Task<bool> VerifyRunnableRegionAsync(string source, RunnableRegionEdit edit) =>
        _scriptParseService.VerifyRunnableRegionAsync(source, edit);

    public bool AutoParse
    {
        get => _autoParse;
        set
        {
            if (!SetProperty(ref _autoParse, value) || _isDisposing)
            {
                return;
            }

            foreach (var (document, request) in _documentParses.ToArray())
            {
                if (value && request is null)
                {
                    QueueAutoParse(document);
                }
                else if (!value && request is { Automatic: true })
                {
                    CancelDocumentParse(document);
                    document.SetParseFeedback("Auto Parse off. Press F8 to parse.", []);
                }
            }
            QueueRestoredOutline();
        }
    }

    private void OnParseDocumentsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var document in _documentParses.Keys.Where(document => !Documents.Contains(document)).ToArray())
        {
            document.PropertyChanged -= OnParseDocumentChanged;
            CancelDocumentParse(document);
            _documentParses.Remove(document);
        }

        foreach (var document in Documents)
        {
            if (_documentParses.TryAdd(document, null))
            {
                document.PropertyChanged += OnParseDocumentChanged;
                QueueAutoParse(document);
            }
        }
        RefreshExplorerParseCounts();
    }

    private void OnParseDocumentChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DocumentTabViewModel.Text) or nameof(DocumentTabViewModel.SourcePath) or
            nameof(DocumentTabViewModel.ParseIssues))
        {
            RefreshExplorerParseCounts();
        }
        if (e.PropertyName == nameof(DocumentTabViewModel.Text) && sender is DocumentTabViewModel document)
        {
            if (ReferenceEquals(SelectedDocument, document)) CancelRestoredOutline();
            document.AwaitingFirstRestoredParse = false;
            QueueAutoParse(document);
        }
    }

    private void QueueAutoParse(DocumentTabViewModel document)
    {
        if (_isDisposing)
        {
            return;
        }

        // Opening a recovered session must not perform load-time module or assembly resolution.
        if (document.AwaitingFirstRestoredParse)
        {
            document.SetParseFeedback("Restored without parsing. Press F8 to parse.", []);
            return;
        }

        // Native parsing can resolve types and assemblies; do not run it for outlining alone.
        if (AutoParse)
        {
            _ = StartDocumentParse(document, automatic: true);
        }
        else
        {
            CancelDocumentParse(document);
            document.SetParseFeedback("Auto Parse off. Press F8 to parse.", []);
        }
    }

    private Task ParseDocumentAsync() =>
        !_isDisposing && SelectedDocument is { } document && _documentParses.ContainsKey(document)
            ? StartDocumentParse(document, automatic: false)
            : Task.CompletedTask;

    internal Task<ScriptDelimiterMatch?> FindEditorDelimiterAsync(string text, int offset, CancellationToken cancellationToken) =>
        _scriptParseService.FindDelimiterMatchAsync(text, offset, cancellationToken);

    internal Task<ScriptFormatResult> FormatEditorSourceAsync(string text, ScriptFormatSelection? selection, CancellationToken cancellationToken) =>
        _scriptParseService.FormatEditorSourceAsync(text, selection, cancellationToken);

    private Task StartDocumentParse(DocumentTabViewModel document, bool automatic)
    {
        if (ReferenceEquals(SelectedDocument, document)) CancelRestoredOutline();
        document.AwaitingFirstRestoredParse = false;
        CancelDocumentParse(document);
        var request = new ParseRequest(document.Text, document.TextRevision, automatic);
        _documentParses[document] = request;
        document.SetParseFeedback(automatic ? "Waiting to parse..." : "Parsing...", []);
        return RunDocumentParseAsync(document, request);
    }

    private async Task RunDocumentParseAsync(DocumentTabViewModel document, ParseRequest request)
    {
        var token = request.Cancellation.Token;
        ScriptParseResult? result = null;
        ParseIssueViewModel[] issues = [];
        string? summary = null;

        try
        {
            if (request.Automatic)
            {
                await Task.Delay(AutoParseDelay, token).ConfigureAwait(false);
            }

            token.ThrowIfCancellationRequested();
            result = request.Automatic
                ? await _scriptParseService.ParseEditorSourceAsync(request.Text, token).ConfigureAwait(false)
                : await _scriptParseService.ParseAsync(request.Text, token).ConfigureAwait(false);
            if (result is null)
            {
                summary = "Auto Parse skipped: full parser context required. Press F8 to parse.";
            }
            else
            {
                issues = result.Issues.OrderBy(issue => issue.Line).ThenBy(issue => issue.Column)
                    .Select(issue => new ParseIssueViewModel(issue)).ToArray();
                summary = FormatParseFeedback(issues.Length, result.IsSyntaxOnly);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            summary = $"Could not parse: {error.Message}";
        }

        await _uiDispatcher.InvokeAsync(() =>
        {
            // Request identity rejects superseded parses even if the text was edited back to the same value.
            if (!_isDisposing &&
                _documentParses.TryGetValue(document, out var current) && ReferenceEquals(current, request))
            {
                _documentParses[document] = null;
                if (document.TextRevision == request.Revision)
                {
                    if (result is not null)
                    {
                        document.SetOutline(result);
                    }

                    if (summary is not null)
                    {
                        document.SetParseFeedback(summary, issues);
                    }
                }
            }

            request.Cancellation.Dispose();
        });
    }

    private static string FormatParseFeedback(int count, bool syntaxOnly)
    {
        var summary = count switch
        {
            0 => "Parse succeeded.",
            1 => "1 parse issue",
            _ => $"{count} parse issues"
        };
        return syntaxOnly ? $"Syntax only: {(count == 0 ? "no issues" : summary)}. Dependencies not resolved." : summary;
    }

    private void CancelDocumentParse(DocumentTabViewModel document)
    {
        if (_documentParses[document] is { } request)
        {
            _documentParses[document] = null;
            request.Cancellation.Cancel();
        }
    }

    private void StopDocumentParsing()
    {
        CancelRestoredOutline();
        Documents.CollectionChanged -= OnParseDocumentsChanged;
        foreach (var document in _documentParses.Keys.ToArray())
        {
            document.PropertyChanged -= OnParseDocumentChanged;
            CancelDocumentParse(document);
        }

        _documentParses.Clear();
    }

    private sealed class ParseRequest(string text, long revision, bool automatic)
    {
        public string Text { get; } = text;
        public long Revision { get; } = revision;
        public bool Automatic { get; } = automatic;
        public CancellationTokenSource Cancellation { get; } = new();
    }
}
