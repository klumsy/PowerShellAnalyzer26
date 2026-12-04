using System.Net;
using System.Management.Automation;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml;
using Avalonia.Threading;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly ConditionalWeakTable<RunspaceTabViewModel, DocumentPreviews> _documentPreviews = new();

    private void QueueDocumentPreviews(RunspaceTabViewModel runspace, long deliveryId, IReadOnlyList<OutputReceivedEvent> outputs)
    {
        if (runspace.IsRetired || _isDisposing || runspace.ExecutionDeliveryId != deliveryId) return;
        _documentPreviews.TryGetValue(runspace, out var state);
        MarkupSource? html = null;
        object? xml = null;
        foreach (var output in outputs)
        {
            var value = output.Value is PSObject wrapper ? wrapper.BaseObject : output.Value;
            if (state?.HtmlStream.IsCollecting != true &&
                (state?.XmlStream.IsActive == true || value is string header && StockXmlOutputStream.IsDeclaration(header)))
            {
                state ??= _documentPreviews.GetValue(runspace, static _ => new());
                if (state.XmlStream.TryAppend(value as string, out var assembled))
                {
                    xml = assembled ?? xml;
                    continue;
                }
            }

            if (value is XmlNode node && node.GetType().Assembly == typeof(XmlNode).Assembly)
            {
                xml = node;
                continue;
            }

            var text = value as string ?? output.Text;
            if (state?.HtmlStream.IsCollecting != true && !text.Contains('<')) continue;
            var prefix = text.AsSpan().TrimStart();
            if (state?.HtmlStream.IsCollecting == true || HtmlOutputStream.IsOpeningBoundary(prefix))
            {
                state ??= _documentPreviews.GetValue(runspace, static _ => new());
                if (state.HtmlStream.TryAppend(text, out var assembled))
                {
                    html = assembled ?? html;
                    continue;
                }
            }

            if (!prefix.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) &&
                (_htmlPresentationService.LooksLikeHtmlDocument(text) || LooksLikeLeadingHtml(text, prefix)))
                html = new(text);
            else if (_xmlPresentationService.LooksLikeXml(text))
                xml = text;
        }
        if (html is null && xml is null) return;
        state ??= _documentPreviews.GetValue(runspace, static _ => new());
        if (html is not null)
            QueuePreview(runspace, state.Html, deliveryId, html, BuildHtmlPreview,
                preview => runspace.PublishHtmlPreview(preview.Document, preview.Blocks),
                error => PublishHtmlPreviewError(runspace, error));
        if (xml is not null)
            QueuePreview(runspace, state.Xml, deliveryId, xml, BuildXmlPreview,
                result => ApplyXmlPreview(runspace, result), error => runspace.XmlStatusText = $"XML preview unavailable: {error.Message}");
    }

    private XmlPresentationResult BuildXmlPreview(object source) => source switch
    {
        XmlNode node => _xmlPresentationService.FormatNode(node),
        StockXmlOutputStream.Capture { Buffer: { } buffer } => _xmlPresentationService.Format(buffer.ToString()),
        StockXmlOutputStream.Capture => throw new InvalidDataException(
            "The streamed document exceeded the 8M-character preview limit. Its output is still in Results Explorer."),
        string text => _xmlPresentationService.Format(text),
        _ => throw new ArgumentException("Unsupported XML preview source.", nameof(source))
    };

    private bool LooksLikeLeadingHtml(string text, ReadOnlySpan<char> prefix)
    {
        if (!prefix.StartsWith('<') || prefix.StartsWith("<!--", StringComparison.Ordinal))
            return _htmlPresentationService.LooksLikeHtml(text);
        // XML with a non-HTML root can still contain tables and other HTML-named nodes.
        var end = prefix.IndexOf('>');
        return end is >= 0 and < 4096 && _htmlPresentationService.LooksLikeHtml(prefix[..(end + 1)].ToString());
    }

    private void QueuePreview<TSource, TResult>(RunspaceTabViewModel runspace, PreviewSlot<TSource> slot, long deliveryId, TSource source,
        Func<TSource, TResult> project, Action<TResult> apply, Action<Exception> fail)
    {
        // Only the latest waiting item matters to a single-document preview. Capture and history are independent.
        slot.Pending = new(deliveryId, source);
        if (!slot.IsRendering) StartPending();

        void StartPending()
        {
            if (slot.Pending is not { } pending) return;
            slot.Pending = null;
            if (_isDisposing || runspace.IsRetired || runspace.ExecutionDeliveryId != pending.DeliveryId) return;
            slot.IsRendering = true;
            _ = ProjectAsync(pending);
        }

        async Task ProjectAsync(PreviewRequest<TSource> request)
        {
            TResult result = default!;
            Exception? failure = null;
            try { result = await Task.Run(() => project(request.Source)).ConfigureAwait(false); }
            catch (Exception error) { failure = error; }

            if (_isDisposing || runspace.IsRetired) return;
            await _uiDispatcher.InvokeAsync(() =>
            {
                slot.IsRendering = false;
                if (_isDisposing || runspace.IsRetired) return;
                if (runspace.ExecutionDeliveryId == request.DeliveryId)
                {
                    if (failure is null) apply(result);
                    else fail(failure);
                }
                StartPending();
            }, DispatcherPriority.Background);
        }
    }

    private HtmlPreview BuildHtmlPreview(MarkupSource source)
    {
        if (source.OverLimit) throw new InvalidDataException("The streamed page exceeded the 8M-character preview limit. Its output is still in Results Explorer.");
        const string title = "HTML Output";
        var markup = source.Content ?? source.Stream!.ToString();
        var kind = _htmlPresentationService.LooksLikeHtmlDocument(markup) ? HtmlContentKind.FullDocument : HtmlContentKind.Fragment;
        var document = _htmlPresentationService.BuildDocument(title, markup, kind);
        try
        {
            return new(document, _htmlPresentationService.BuildRenderDocument(title, markup, kind).Blocks.Select(ToHtmlBlockViewModel).ToArray());
        }
        catch (Exception error)
        {
            // A structured fallback failure must not prevent navigation of the actual HTML document.
            return new(document, [new HtmlParagraphBlockViewModel($"Structured preview unavailable: {error.Message}")]);
        }
    }

    private static void PublishHtmlPreviewError(RunspaceTabViewModel runspace, Exception error)
    {
        var message = $"HTML preview unavailable: {error.Message}";
        runspace.PublishHtmlPreview($"<html><body><p>{WebUtility.HtmlEncode(message)}</p></body></html>",
            [new HtmlParagraphBlockViewModel(message)], isCapture: false);
    }

    private static void ApplyXmlPreview(RunspaceTabViewModel runspace, XmlPresentationResult result)
    {
        runspace.XmlPreview = result;
        runspace.XmlStatusText = result.IsWellFormed ? XmlCaption(result) : string.IsNullOrWhiteSpace(result.ErrorMessage)
            ? "Raw XML-like text view." : $"XML parse fallback: {result.ErrorMessage}";

        static string XmlCaption(XmlPresentationResult result) => result.Elements.Count > 0
            ? $"XML  /  {result.Elements.Count:N0}{(result.IsOutlineLimited ? "+" : "")} elements indexed"
            : result.IsOutlineLimited ? "Formatted XML  /  Outline unavailable" : "Formatted XML view.";
    }

    private void RetireDocumentPreviews(RunspaceTabViewModel runspace)
    {
        if (!_documentPreviews.TryGetValue(runspace, out var state)) return;
        state.Xml.Pending = null;
        state.Html.Pending = null;
        state.HtmlStream.Reset();
        state.XmlStream.Reset();
    }

    private void FinishDocumentPreviewStream(RunspaceTabViewModel runspace)
    {
        if (!_documentPreviews.TryGetValue(runspace, out var state)) return;
        if (state.XmlStream.HasOpenRoot && !state.Xml.IsRendering)
            runspace.XmlStatusText = "Incomplete streamed XML. The original output is still in Results Explorer.";
        state.XmlStream.Reset();
        state.HtmlStream.Reset();
    }

    private sealed record HtmlPreview(string Document, IReadOnlyList<HtmlBlockViewModel> Blocks);
    private sealed record PreviewRequest<T>(long DeliveryId, T Source);
    private sealed class PreviewSlot<T>
    {
        internal bool IsRendering;
        internal PreviewRequest<T>? Pending;
    }
    private sealed class DocumentPreviews
    {
        internal PreviewSlot<MarkupSource> Html { get; } = new();
        internal PreviewSlot<object> Xml { get; } = new();
        internal HtmlOutputStream HtmlStream { get; } = new();
        internal StockXmlOutputStream XmlStream { get; } = new();
    }

    private sealed record MarkupSource(string? Content = null, StringBuilder? Stream = null, bool OverLimit = false);

    private sealed class HtmlOutputStream
    {
        private const int CharacterLimit = 8 * 1024 * 1024;
        private string? _closingTag;
        private StringBuilder? _parts;

        internal bool IsCollecting => _closingTag is not null;

        internal static bool IsOpeningBoundary(ReadOnlySpan<char> text) =>
            IsDocumentStart(text) || text.TrimEnd().Equals("<table>", StringComparison.OrdinalIgnoreCase);

        internal bool TryAppend(string text, out MarkupSource? completed)
        {
            completed = null;
            var line = text.AsSpan().Trim();
            var startsDocument = IsDocumentStart(line);
            if (startsDocument && IsCollecting) Reset();
            if (_closingTag is null)
            {
                // A complete markup string may omit </html>. Only the standalone stock doctype starts a stream.
                if (startsDocument && line.IndexOf('>') == line.Length - 1) _closingTag = "</html>";
                else if (line.Equals("<table>", StringComparison.OrdinalIgnoreCase)) _closingTag = "</table>";
                else return false;
                _parts = new();
            }

            if (_parts is { } parts)
            {
                if (text.Length > CharacterLimit - parts.Length - Environment.NewLine.Length) _parts = null;
                else parts.AppendLine(text);
            }
            if (line.EndsWith(_closingTag, StringComparison.OrdinalIgnoreCase))
            {
                completed = new(Stream: _parts, OverLimit: _parts is null);
                Reset();
            }
            return true;
        }

        internal void Reset() => (_closingTag, _parts) = (null, null);

        private static bool IsDocumentStart(ReadOnlySpan<char> text) =>
            text.StartsWith("<!DOCTYPE html", StringComparison.OrdinalIgnoreCase);
    }
}
