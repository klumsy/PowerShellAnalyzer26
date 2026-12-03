using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.Snippets;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    private sealed record SnippetChoiceRow(string Value)
    {
        public override string ToString() => Value.Length == 0 ? "(empty)" : Value;
    }

    private IReadOnlyDictionary<IActiveElement, IReadOnlyList<string>>? _snippetChoices;
    private IActiveElement? _snippetChoiceField;

    private void WireSnippetChoices()
    {
        var view = Editor.TextArea.TextView;
        SnippetChoicePopup.PlacementTarget = view;
        view.ScrollOffsetChanged += (_, _) => UpdateSnippetChoicePlacement();
        SnippetChoiceList.AddHandler(PointerReleasedEvent, OnSnippetChoiceReleased, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private bool ShowSnippetChoices(IActiveElement field)
    {
        CloseSnippetChoices();
        if (_snippetChoices is null || !_snippetChoices.TryGetValue(field, out var values) ||
            field.Segment is not { } span || !Editor.TextArea.IsFocused)
            return false;
        var text = Editor.Document.GetText(span.Offset, span.Length);
        var rows = values.Select(value => new SnippetChoiceRow(value)).ToArray();
        SnippetChoiceList.ItemsSource = rows;
        SnippetChoiceList.SelectedIndex = Math.Max(0, Array.FindIndex(rows, row => row.Value == text));
        _snippetChoiceField = field;
        if (!UpdateSnippetChoicePlacement()) return false;
        SnippetChoicePopup.IsOpen = true;
        SnippetChoiceList.ScrollIntoView(SnippetChoiceList.SelectedIndex);
        return true;
    }

    private bool UpdateSnippetChoicePlacement()
    {
        if (_snippetChoiceField?.Segment is not { } span) return false;
        if (Editor.CaretOffset < span.Offset || Editor.CaretOffset > span.EndOffset || !IsEffectivelyVisible)
        {
            CloseSnippetChoices();
            return false;
        }
        var view = Editor.TextArea.TextView;
        var start = new TextViewPosition(Editor.Document.GetLocation(span.Offset));
        var top = view.GetVisualPosition(start, VisualYPosition.LineTop) - view.ScrollOffset;
        var bottom = view.GetVisualPosition(start, VisualYPosition.LineBottom) - view.ScrollOffset;
        if (bottom.Y <= 0 || top.Y >= view.Bounds.Height || view.Bounds.Width <= 0)
        {
            CloseSnippetChoices();
            return false;
        }
        SnippetChoicePopup.PlacementRect = new Rect(Math.Clamp(top.X, 0, Math.Max(0, view.Bounds.Width - 1)), top.Y, 1,
            Math.Max(1, bottom.Y - top.Y));
        return true;
    }

    private void CloseSnippetChoices()
    {
        if (_snippetChoiceField is null) return;
        _snippetChoiceField = null;
        SnippetChoicePopup.IsOpen = false;
        SnippetChoiceList.ItemsSource = null;
    }

    private bool TryHandleSnippetChoiceKey(KeyEventArgs e, IActiveElement active)
    {
        if (e.Key == Key.Down && e.KeyModifiers == KeyModifiers.Alt && ShowSnippetChoices(active))
            return e.Handled = true;
        if (!ReferenceEquals(_snippetChoiceField, active) || !SnippetChoicePopup.IsOpen) return false;
        if (e.KeyModifiers != KeyModifiers.None)
        {
            if (e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.Shift) CloseSnippetChoices();
            return false;
        }
        var max = SnippetChoiceList.ItemCount - 1;
        var next = e.Key switch
        {
            Key.Down => Math.Min(max, SnippetChoiceList.SelectedIndex + 1),
            Key.Up => Math.Max(0, SnippetChoiceList.SelectedIndex - 1),
            Key.Home => 0,
            Key.End => max,
            _ => -1
        };
        if (next >= 0)
        {
            SnippetChoiceList.SelectedIndex = next;
            SnippetChoiceList.ScrollIntoView(next);
            return e.Handled = true;
        }
        if (e.Key is Key.Enter or Key.Tab && SnippetChoiceList.SelectedItem is SnippetChoiceRow row)
        {
            ApplySnippetChoice(row);
            return e.Handled = e.Key == Key.Enter;
        }
        if (e.Key != Key.Escape) return false;
        CloseSnippetChoices();
        return e.Handled = true;
    }

    private void OnSnippetChoiceReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Left && e.Source is Visual source &&
            source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { DataContext: SnippetChoiceRow row })
        {
            e.Handled = true;
            ApplySnippetChoice(row);
        }
    }

    private void ApplySnippetChoice(SnippetChoiceRow row)
    {
        var field = _snippetChoiceField;
        if (SnippetChoiceList.ItemsSource is not SnippetChoiceRow[] rows || !rows.Any(item => ReferenceEquals(item, row))) return;
        CloseSnippetChoices();
        if (_activeSnippet is null || field?.Segment is not { } span || !field.IsEditable ||
            Editor.CaretOffset < span.Offset || Editor.CaretOffset > span.EndOffset) return;
        if (Editor.Document.GetText(span.Offset, span.Length) != row.Value)
        {
            Editor.Select(span.Offset, span.Length);
            Editor.SelectedText = row.Value;
        }
        if (field.Segment is { } edited)
        {
            Editor.Select(edited.Offset, edited.Length);
            Editor.CaretOffset = edited.EndOffset;
        }
    }
}
