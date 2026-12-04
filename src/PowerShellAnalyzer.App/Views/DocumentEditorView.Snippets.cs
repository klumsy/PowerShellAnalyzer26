using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit.Document;
using AvaloniaEdit.Snippets;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

internal sealed record SnippetEditorTarget(DocumentTabViewModel Document, long Revision, long PathRevision, int Offset, string Selection);

public partial class DocumentEditorView
{
    private InsertionContext? _activeSnippet;
    private LinkedSnippetSession? _linkedSnippet;
    private TextAnchor? _snippetEnd;
    private IReadOnlyList<IActiveElement>? _orderedSnippetFields;
    private bool HasEditorSnippet => _activeSnippet is not null || _linkedSnippet is not null;

    internal SnippetEditorTarget? GetSnippetEditorTarget() => DataContext is DocumentTabViewModel document
        ? new(document, document.TextRevision, document.SourcePathRevision, Editor.SelectionStart, Editor.SelectedText) : null;

    public void InsertSnippet(SnippetDefinition definition)
    {
        if (string.IsNullOrEmpty(definition.ScriptText))
        {
            return;
        }

        NumberedSnippetLayout? layout = null;
        if (definition.UsesTabStops)
        {
            if (DataContext is not DocumentTabViewModel document) return;
            var start = Editor.SelectionStart;
            var line = Editor.Document.GetLineByOffset(start);
            var prefix = Editor.Document.GetText(line.Offset, start - line.Offset);
            var context = new NumberedSnippetContext(Editor.SelectedText,
                prefix.AsSpan().IndexOfAnyExcept(' ', '\t') >= 0 ? "" : prefix,
                document.SourcePath is { } path ? Path.GetFileName(path) : document.Title, document.SourcePath);
            if (!NumberedSnippetTemplate.TryParse(definition.ScriptText, context, out layout, out var error))
            {
                if (this.FindAncestorOfType<MainWindow>()?.DataContext is MainWindowViewModel owner)
                    owner.StatusText = error ?? "The snippet cannot be inserted in this editor context.";
                return;
            }
        }

        EndEditorSnippet();
        CancelAliasExpansion();
        DismissCompletion();
        DismissSignatureHelp();
        if (layout is not null)
        {
            InsertNumberedSnippet(layout);
            return;
        }
        var occurrences = SnippetFieldLayout.Resolve(definition);
        if (occurrences.Count == 0)
        {
            ReplaceSelection(definition.ScriptText);
            FocusEditor();
            return;
        }

        var snippet = new Snippet();
        var fields = new Dictionary<string, SnippetReplaceableTextElement>(StringComparer.Ordinal);
        var offset = 0;
        foreach (var occurrence in occurrences)
        {
            AppendText(occurrence.Offset);
            if (fields.TryGetValue(occurrence.Value, out var field))
            {
                snippet.Elements.Add(new SnippetBoundElement { TargetElement = field });
            }
            else
            {
                field = new SnippetReplaceableTextElement { Text = occurrence.Value };
                fields.Add(occurrence.Value, field);
                snippet.Elements.Add(field);
            }
            offset = occurrence.Offset + occurrence.Value.Length;
        }
        AppendText(definition.ScriptText.Length);
        ActivateSnippet(snippet);

        void AppendText(int end)
        {
            if (end > offset)
            {
                snippet.Elements.Add(new SnippetTextElement { Text = definition.ScriptText[offset..end] });
            }
        }
    }

    private void InsertNumberedSnippet(NumberedSnippetLayout layout)
    {
        if (layout.FinalParentIndex >= 0 || layout.Fields.Any(field => field.ParentIndex >= 0) ||
            layout.Fields.Zip(layout.Fields.Skip(1)).Any(pair => pair.First.Offset + pair.First.Text.Length == pair.Second.Offset))
        {
            InsertLinkedSnippet(layout);
            return;
        }
        var snippet = new Snippet();
        var fields = new SortedDictionary<int, SnippetReplaceableTextElement>();
        var choices = new Dictionary<SnippetReplaceableTextElement, IReadOnlyList<string>>();
        foreach (var occurrence in layout.Fields)
        {
            if (occurrence.Transform is not null || fields.ContainsKey(occurrence.Number)) continue;
            var field = new SnippetReplaceableTextElement { Text = occurrence.Text };
            fields.Add(occurrence.Number, field);
            if (occurrence.Choices is { Count: > 0 } items) choices.Add(field, items);
        }
        var insertedFields = new HashSet<int>();
        var offset = 0;
        for (var i = 0; i < layout.Fields.Count; i++)
        {
            var occurrence = layout.Fields[i];
            if (i == layout.FieldsBeforeFinal) AddFinal(i);
            AddLiteral(occurrence.Offset);
            var field = fields[occurrence.Number];
            if (occurrence.Transform is { } transform)
                snippet.Elements.Add(new TransformedSnippetMirror(transform, occurrence.Text) { TargetElement = field });
            else if (insertedFields.Add(occurrence.Number))
                snippet.Elements.Add(field);
            else
                snippet.Elements.Add(new SnippetBoundElement { TargetElement = field });
            offset = occurrence.Offset + occurrence.Text.Length;
        }
        if (layout.FieldsBeforeFinal == layout.Fields.Count) AddFinal(layout.Fields.Count);
        AddLiteral(layout.Text.Length);
        ActivateSnippet(snippet, fields.Values.ToArray(), choices);

        void AddFinal(int index)
        {
            AddLiteral(layout.FinalOffset);
            var previous = index > 0 ? layout.Fields[index - 1] : (NumberedSnippetField?)null;
            var afterField = previous is { } field && field.Offset + field.Text.Length == layout.FinalOffset;
            snippet.Elements.Add(new FinalSnippetCaret(afterField));
        }

        void AddLiteral(int end)
        {
            if (end > offset) snippet.Elements.Add(new SnippetTextElement { Text = layout.Text[offset..end] });
            offset = end;
        }
    }

    private void InsertLinkedSnippet(NumberedSnippetLayout layout)
    {
        IActiveElement first;
        using (Editor.Document.RunUpdate())
        {
            var start = Editor.SelectionStart;
            Editor.SelectedText = string.Empty;
            Editor.CaretOffset = start;
            var session = _linkedSnippet = new LinkedSnippetSession(layout, Editor.TextArea, start);
            session.Ended += OnLinkedSnippetEnded;
            _orderedSnippetFields = session.Fields;
            _snippetChoices = session.Choices;
            first = _orderedSnippetFields[0];
            SelectSnippetField(first);
            ShowSnippetStatus();
        }
        FocusEditor();
        ShowSnippetChoices(first);
    }

    private sealed class TransformedSnippetMirror(NumberedSnippetTransform transform, string initialText) : SnippetBoundElement
    {
        private string _lastValidText = initialText;

        public override string ConvertText(string input)
        {
            if (transform.TryApply(input, out var text)) _lastValidText = text;
            return _lastValidText;
        }
    }

    private sealed class FinalSnippetCaret(bool afterField) : SnippetElement
    {
        public override void Insert(InsertionContext context)
        {
            var position = context.InsertionPosition;
            TextAnchor? final = null;
            context.InsertionCompleted += (_, _) =>
            {
                final = context.Document.CreateAnchor(position);
                final.MovementType = afterField ? AnchorMovementType.AfterInsertion : AnchorMovementType.BeforeInsertion;
                final.SurviveDeletion = true;
            };
            context.Deactivated += (_, e) =>
            {
                if (final is not null && e.Reason is DeactivateReason.ReturnPressed or DeactivateReason.NoActiveElements)
                    context.TextArea.Caret.Offset = final.Offset;
            };
        }
    }

    private void ActivateSnippet(Snippet snippet, IReadOnlyList<SnippetReplaceableTextElement>? numbered = null,
        IReadOnlyDictionary<SnippetReplaceableTextElement, IReadOnlyList<string>>? choices = null)
    {
        using (Editor.Document.RunUpdate())
        {
            // Replace the exact selection before native insertion measures indentation.
            var start = Editor.SelectionStart;
            Editor.SelectedText = string.Empty;
            Editor.CaretOffset = start;
            var active = snippet.Insert(Editor.TextArea);
            if (numbered is not { Count: 0 })
            {
                _activeSnippet = active;
                if (numbered is null)
                {
                    _snippetEnd = Editor.Document.CreateAnchor(active.InsertionPosition);
                    _snippetEnd.MovementType = AnchorMovementType.AfterInsertion;
                    _snippetEnd.SurviveDeletion = true;
                }
                else
                {
                    _orderedSnippetFields = numbered.Select(active.GetActiveElement).ToArray();
                    if (choices is { Count: > 0 })
                        _snippetChoices = choices.ToDictionary(choice => active.GetActiveElement(choice.Key), choice => choice.Value);
                    SelectSnippetField(_orderedSnippetFields[0]);
                }
                active.Deactivated += OnSnippetDeactivated;
                ShowSnippetStatus();
            }
        }
        FocusEditor();
        if (_orderedSnippetFields is { Count: > 0 } fields) ShowSnippetChoices(fields[0]);
    }

    private bool TryHandleSnippetKey(KeyEventArgs e)
    {
        if (!HasEditorSnippet)
        {
            return false;
        }

        var fields = (_orderedSnippetFields ?? _activeSnippet!.ActiveElements.Where(element => element.IsEditable))
            .Where(element => element.Segment is not null).ToArray();
        var caret = Editor.CaretOffset;
        var active = _linkedSnippet is { } session ? Array.IndexOf(fields, session.Resolve(caret)) :
            Array.FindIndex(fields, field => field.Segment is { } span && caret >= span.Offset && caret <= span.EndOffset);
        if (active < 0 || (e.Key == Key.Space && e.KeyModifiers.HasFlag(KeyModifiers.Control)))
        {
            EndEditorSnippet();
            return false;
        }

        if (TryHandleSnippetChoiceKey(e, fields[active])) return true;

        if (e.Key == Key.Tab && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
            var next = active + (e.KeyModifiers == KeyModifiers.Shift ? -1 : 1);
            if (next == fields.Length)
            {
                FinishEditorSnippet(DeactivateReason.ReturnPressed);
            }
            else if (next >= 0)
            {
                SelectSnippetField(fields[next]);
                ShowSnippetChoices(fields[next]);
            }
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Enter or Key.Escape)
        {
            FinishEditorSnippet(e.Key == Key.Enter ? DeactivateReason.ReturnPressed : DeactivateReason.EscapePressed);
            e.Handled = true;
        }
        return e.Handled;
    }

    private void SelectSnippetField(IActiveElement field)
    {
        if (field.Segment is not { } span) return;
        _linkedSnippet?.Select(field);
        Editor.Select(span.Offset, span.Length);
        Editor.CaretOffset = span.EndOffset;
    }

    private void ShowSnippetStatus()
    {
        SnippetModeStatus.Text = _snippetChoices is { Count: > 0 } ? "Snippet: Tab fields | Alt+Down choices" : "Snippet: Tab fields";
        SnippetModeStatus.IsVisible = true;
    }

    private void EndEditorSnippet()
    {
        _linkedSnippet?.End(moveToFinal: false);
        _activeSnippet?.Deactivate(new SnippetEventArgs(DeactivateReason.Unknown));
    }

    private void FinishEditorSnippet(DeactivateReason reason)
    {
        var caret = reason == DeactivateReason.ReturnPressed ? _snippetEnd?.Offset : null;
        _linkedSnippet?.End(moveToFinal: reason == DeactivateReason.ReturnPressed);
        _activeSnippet?.Deactivate(new SnippetEventArgs(reason));
        if (caret is { } offset)
        {
            Editor.CaretOffset = offset;
        }
        Editor.Select(Editor.CaretOffset, 0);
    }

    private void OnSnippetDeactivated(object? sender, SnippetEventArgs e)
    {
        if (sender is InsertionContext snippet)
        {
            snippet.Deactivated -= OnSnippetDeactivated;
        }
        if (ReferenceEquals(_activeSnippet, sender))
        {
            _activeSnippet = null;
            ClearSnippetUi();
        }
    }

    private void OnLinkedSnippetEnded(object? sender, EventArgs args)
    {
        if (sender is not LinkedSnippetSession session) return;
        session.Ended -= OnLinkedSnippetEnded;
        if (!ReferenceEquals(_linkedSnippet, session)) return;
        _linkedSnippet = null;
        ClearSnippetUi();
    }

    private void ClearSnippetUi()
    {
        _snippetEnd = null;
        _orderedSnippetFields = null;
        _snippetChoices = null;
        CloseSnippetChoices();
        SnippetModeStatus.IsVisible = false;
    }
}
