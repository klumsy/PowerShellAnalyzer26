using Avalonia.Media;
using Avalonia.Media.Immutable;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.Snippets;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Editor;

internal sealed class AdjacentSnippetSession : IBackgroundRenderer
{
    private const int LinkTextLimit = 65536;
    private static readonly IBrush FieldFill = new ImmutableSolidColorBrush(Color.FromArgb(45, 86, 193, 178));

    private readonly NumberedSnippetLayout _layout;
    private readonly SortedDictionary<int, Site> _primary = [];
    private readonly List<Site> _sites = [];
    private readonly HashSet<int> _dirty = [];
    private TextArea? _textArea;
    private TextDocument? _document;
    private Site? _active;
    private int _finalOffset;
    private bool _syncing;
    private bool _invalid;

    internal AdjacentSnippetSession(NumberedSnippetLayout layout, TextArea textArea, int start)
    {
        _layout = layout;
        _textArea = textArea;
        _document = textArea.Document;
        var context = new InsertionContext(textArea, start);
        var choices = new Dictionary<IActiveElement, IReadOnlyList<string>>();
        var offset = 0;
        for (var index = 0; index <= _layout.Fields.Count; index++)
        {
            if (index == _layout.FieldsBeforeFinal)
            {
                InsertLiteral(_layout.FinalOffset);
                _finalOffset = context.InsertionPosition;
            }
            if (index == _layout.Fields.Count) break;
            var field = _layout.Fields[index];
            InsertLiteral(field.Offset);
            var siteStart = context.InsertionPosition;
            context.InsertText(field.Text);
            var site = new Site(field.Number, index, siteStart, context.InsertionPosition - siteStart, field.Transform,
                field.Transform is null && !_primary.ContainsKey(field.Number));
            _sites.Add(site);
            if (site.IsEditable)
            {
                _primary.Add(field.Number, site);
                if (field.Choices is { Count: > 0 } options) choices.Add(site, options);
            }
            offset = field.Offset + field.Text.Length;
        }
        InsertLiteral(_layout.Text.Length);
        Choices = choices;
        _document.Changed += TrackChange;
        _document.TextChanged += SyncMirrors;
        textArea.TextView.BackgroundRenderers.Add(this);

        void InsertLiteral(int end)
        {
            if (end != offset) context.InsertText(_layout.Text[offset..end]);
            offset = end;
        }
    }

    public KnownLayer Layer => KnownLayer.Background;
    internal IReadOnlyList<IActiveElement> Fields => _primary.Values.ToArray();
    internal IReadOnlyDictionary<IActiveElement, IReadOnlyList<string>> Choices { get; }
    internal event EventHandler? Ended;

    internal void Select(IActiveElement field) => _active = (Site)field;

    internal IActiveElement? Resolve(int caret) => ResolveSite(caret, caret);

    private Site? ResolveSite(int start, int end)
    {
        if (_active is { } active && active.Contains(start, end)) return active;
        Site? candidate = null;
        foreach (var site in _primary.Values)
        {
            if (!site.Contains(start, end)) continue;
            if (candidate is not null) return null;
            candidate = site;
        }
        return candidate;
    }

    private void TrackChange(object? sender, DocumentChangeEventArgs change)
    {
        if (_syncing || _invalid) return;
        var site = ResolveSite(change.Offset, change.Offset + change.RemovalLength);
        if (site is null)
        {
            _invalid = true;
            return;
        }
        _active = site;
        Resize(site, change.InsertionLength - change.RemovalLength);
        _dirty.Add(site.Number);
    }

    private void SyncMirrors(object? sender, EventArgs args)
    {
        if (_syncing || _document is not { } document || _textArea is not { } textArea) return;
        var length = _sites.Sum(site => (long)site.Length);
        if (_invalid || length > LinkTextLimit)
        {
            End(moveToFinal: false);
            return;
        }
        if (_dirty.Count == 0) return;

        var updates = new List<(Site Site, string Text)>();
        foreach (var number in _dirty)
        {
            var value = document.GetText(_primary[number].Segment);
            foreach (var site in _sites.Where(site => site.Number == number && !site.IsEditable))
            {
                var text = value;
                if (site.Transform is { } transform && !transform.TryApply(value, out text)) continue;
                length += text.Length - site.Length;
                updates.Add((site, text));
            }
        }
        _dirty.Clear();
        if (length > LinkTextLimit)
        {
            End(moveToFinal: false);
            return;
        }

        var caretSite = _active is { } active && active.Contains(textArea.Caret.Offset, textArea.Caret.Offset) ? active : null;
        var caretDistance = caretSite is null ? 0 : textArea.Caret.Offset - caretSite.Offset;
        _syncing = true;
        try
        {
            foreach (var (site, text) in updates)
            {
                if (text == document.GetText(site.Segment)) continue;
                document.Replace(site.Offset, site.Length, text);
                Resize(site, text.Length - site.Length);
            }
        }
        finally { _syncing = false; }
        if (caretSite is not null && textArea.Caret.Offset != caretSite.Offset + caretDistance)
            textArea.Caret.Offset = caretSite.Offset + caretDistance;
        textArea.TextView.InvalidateLayer(Layer);
    }

    private void Resize(Site site, int delta)
    {
        // Source order distinguishes coincident zero-length fields and the final caret.
        site.Length += delta;
        for (var index = site.Ordinal + 1; index < _sites.Count; index++) _sites[index].Offset += delta;
        if (site.Ordinal < _layout.FieldsBeforeFinal) _finalOffset += delta;
    }

    internal void End(bool moveToFinal)
    {
        if (_document is not { } document || _textArea is not { } textArea) return;
        _document = null;
        _textArea = null;
        document.Changed -= TrackChange;
        document.TextChanged -= SyncMirrors;
        textArea.TextView.BackgroundRenderers.Remove(this);
        if (moveToFinal) textArea.Caret.Offset = _finalOffset;
        Ended?.Invoke(this, EventArgs.Empty);
    }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (!textView.VisualLinesValid || _invalid) return;
        var geometry = new BackgroundGeometryBuilder { AlignToWholePixels = true };
        foreach (var site in _primary.Values)
        {
            if (site.Length > 0) geometry.AddSegment(textView, site.Segment);
        }
        if (geometry.CreateGeometry() is { } shape) drawingContext.DrawGeometry(FieldFill, null, shape);
    }

    private sealed class Site(int number, int ordinal, int offset, int length, NumberedSnippetTransform? transform, bool editable) : IActiveElement
    {
        public int Number { get; } = number;
        public int Ordinal { get; } = ordinal;
        public int Offset { get; set; } = offset;
        public int Length { get; set; } = length;
        public NumberedSnippetTransform? Transform { get; } = transform;
        public bool IsEditable { get; } = editable;
        public ISegment Segment => new SimpleSegment(Offset, Length);
        public bool Contains(int start, int end) => start >= Offset && end <= Offset + Length;
        public void OnInsertionCompleted() { }
        public void Deactivate(SnippetEventArgs args) { }
    }
}
