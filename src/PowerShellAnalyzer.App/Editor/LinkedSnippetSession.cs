using System.Text;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.Snippets;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Editor;

internal sealed class LinkedSnippetSession : IBackgroundRenderer
{
    private const int LinkTextLimit = 65536;
    private static readonly IBrush FieldFill = new ImmutableSolidColorBrush(Color.FromArgb(45, 86, 193, 178));

    private readonly NumberedSnippetLayout _layout;
    private readonly int _startOffset;
    private readonly SortedDictionary<int, Site> _primary = [];
    private readonly List<Site> _sites = [];
    private readonly HashSet<int> _dirty = [];
    private TextArea? _textArea;
    private TextDocument? _document;
    private Site? _active;
    private int _endOffset;
    private int _finalOffset;
    private bool _syncing;
    private bool _invalid;

    internal LinkedSnippetSession(NumberedSnippetLayout layout, TextArea textArea, int start)
    {
        _layout = layout;
        _startOffset = start;
        _textArea = textArea;
        _document = textArea.Document;
        var context = new InsertionContext(textArea, start);
        var choices = new Dictionary<IActiveElement, IReadOnlyList<string>>();
        var positions = new int[layout.Text.Length + 1];
        var rendered = RenderBody(layout.Text, context, positions);
        for (var index = 0; index < layout.Fields.Count; index++)
        {
            var field = layout.Fields[index];
            var offset = positions[field.Offset];
            var parent = field.ParentIndex >= 0 ? _sites[field.ParentIndex] : null;
            var site = new Site(field.Number, index, start + offset, positions[field.Offset + field.Text.Length] - offset, parent, field.Transform,
                field.Transform is null && !_primary.ContainsKey(field.Number));
            _sites.Add(site);
            if (site.IsEditable)
            {
                _primary.Add(field.Number, site);
                if (field.Choices is { Count: > 0 } options) choices.Add(site, options);
            }
        }
        _finalOffset = start + positions[layout.FinalOffset];
        _endOffset = start + rendered.Length;
        _document.Insert(start, rendered);
        Choices = choices;
        _document.Changed += TrackChange;
        _document.TextChanged += SyncMirrors;
        textArea.TextView.BackgroundRenderers.Add(this);

    }

    private static string RenderBody(string text, InsertionContext context, int[] positions)
    {
        var rendered = new StringBuilder();
        for (var index = 0; index < text.Length; index++)
        {
            switch (text[index])
            {
                case '\t': rendered.Append(context.Tab); break;
                case '\n' when index > 0 && text[index - 1] == '\r': break;
                case '\n' or '\r': rendered.Append(context.LineTerminator).Append(context.Indentation); break;
                default: rendered.Append(text[index]); break;
            }
            positions[index + 1] = rendered.Length;
        }
        return rendered.ToString();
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
            if (candidate is null || site.IsWithin(candidate)) candidate = site;
            else if (!candidate.IsWithin(site)) return null;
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
        TrackRange(site, change.Offset, change.RemovalLength, change.InsertionLength);
    }

    private void SyncMirrors(object? sender, EventArgs args)
    {
        if (_syncing || _document is not { } document || _textArea is not { } textArea) return;
        if (_invalid || _endOffset - _startOffset > LinkTextLimit)
        {
            End(moveToFinal: false);
            return;
        }
        if (_dirty.Count == 0) return;

        var caretSite = _active is { } active && active.Contains(textArea.Caret.Offset, textArea.Caret.Offset) ? active : null;
        var caretDistance = caretSite is null ? 0 : textArea.Caret.Offset - caretSite.Offset;
        // Stage inside the bounded snippet before applying any mirror edits to the document.
        var slice = new StringBuilder(document.GetText(_startOffset, _endOffset - _startOffset));
        var updates = new List<(int Offset, int Removed, string Text)>();
        foreach (var number in _layout.UpdateOrder)
        {
            if (!_dirty.Remove(number) || !_primary.TryGetValue(number, out var primary) || primary.Retired) continue;
            var value = slice.ToString(primary.Offset - _startOffset, primary.Length);
            foreach (var site in _sites.Where(site => site.Number == number && !site.IsEditable && !site.Retired))
            {
                var text = value;
                if (site.Transform is { } transform && !transform.TryApply(value, out text)) continue;
                var local = site.Offset - _startOffset;
                if (text == slice.ToString(local, site.Length)) continue;
                if (text.Length > LinkTextLimit - (slice.Length - site.Length))
                {
                    End(moveToFinal: false);
                    return;
                }
                updates.Add((site.Offset, site.Length, text));
                slice.Remove(local, site.Length).Insert(local, text);
                TrackRange(site, site.Offset, site.Length, text.Length);
            }
        }
        _dirty.Clear();
        _syncing = true;
        try
        {
            foreach (var (offset, removed, text) in updates) document.Replace(offset, removed, text);
        }
        finally { _syncing = false; }
        if (caretSite is not null && textArea.Caret.Offset != caretSite.Offset + caretDistance)
            textArea.Caret.Offset = caretSite.Offset + caretDistance;
        textArea.TextView.InvalidateLayer(Layer);
    }

    private void TrackRange(Site site, int offset, int removed, int added)
    {
        var end = offset + removed;
        var delta = added - removed;
        var replacesWholeField = removed > 0 && offset == site.Offset && removed == site.Length;
        site.Length += delta;
        _endOffset += delta;
        if (site.IsEditable) _dirty.Add(site.Number);
        for (var parent = site.Parent; parent is not null; parent = parent.Parent)
        {
            parent.Length += delta;
            _dirty.Add(parent.Number);
        }
        for (var index = site.Ordinal + 1; index < _sites.Count; index++)
        {
            var next = _sites[index];
            if (next.Retired) continue;
            if (!next.IsWithin(site)) next.Offset += delta;
            else if (replacesWholeField || next.Parent?.Retired == true || AffectsChild(next)) next.Retired = true;
            else if (next.Offset >= end) next.Offset += delta;
        }

        // Source order distinguishes coincident stops, except when the caret is inside the edited parent.
        if (_layout.FinalParentIndex >= 0 && _sites[_layout.FinalParentIndex] is { } finalParent &&
            (ReferenceEquals(finalParent, site) || finalParent.IsWithin(site)))
        {
            if (end <= _finalOffset) _finalOffset += delta;
            else if (offset <= _finalOffset) _finalOffset = offset + added;
        }
        else if (site.Ordinal < _layout.FieldsBeforeFinal) _finalOffset += delta;

        bool AffectsChild(Site child) => child.Length == 0 ? removed > 0 && offset <= child.Offset && child.Offset < end
            : offset < child.Offset + child.Length && end > child.Offset;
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
            if (!site.Retired && site.Length > 0) geometry.AddSegment(textView, site.Range);
        }
        if (geometry.CreateGeometry() is { } shape) drawingContext.DrawGeometry(FieldFill, null, shape);
    }

    private sealed class Site(int number, int ordinal, int offset, int length, Site? parent, NumberedSnippetTransform? transform, bool editable) : IActiveElement
    {
        public int Number { get; } = number;
        public int Ordinal { get; } = ordinal;
        public int Offset { get; set; } = offset;
        public int Length { get; set; } = length;
        public Site? Parent { get; } = parent;
        public bool Retired { get; set; }
        public NumberedSnippetTransform? Transform { get; } = transform;
        public bool IsEditable { get; } = editable;
        public ISegment Range => new SimpleSegment(Offset, Length);
        public ISegment? Segment => Retired ? null : Range;
        public bool Contains(int start, int end) => !Retired && start >= Offset && end <= Offset + Length;
        public bool IsWithin(Site ancestor)
        {
            for (var item = Parent; item is not null; item = item.Parent)
                if (ReferenceEquals(item, ancestor)) return true;
            return false;
        }
        public void OnInsertionCompleted() { }
        public void Deactivate(SnippetEventArgs args) { }
    }
}
