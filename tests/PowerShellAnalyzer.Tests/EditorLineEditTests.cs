using AvaloniaEdit.Document;
using PowerShellAnalyzer.App.Editor;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorLineEditTests
{
    [Theory]
    [InlineData(EditorLineAction.MoveUp, "alpha\r\nbra^vo\ncharlie", "bra^vo\r\nalpha\ncharlie")]
    [InlineData(EditorLineAction.MoveDown, "alpha\r\nbra^vo\ncharlie\rdelta", "alpha\r\ncharlie\nbra^vo\rdelta")]
    [InlineData(EditorLineAction.MoveDown, "head\r\n^one\ntwo\r\n|next", "head\r\nnext\r\n^one\ntwo|")]
    [InlineData(EditorLineAction.MoveUp, "lead\n|one\r\ntwo\n^tail\n", "|one\r\ntwo\n^lead\ntail\n")]
    [InlineData(EditorLineAction.DuplicateUp, "alpha\r\nb^ravo", "alpha\r\nb^ravo\r\nbravo")]
    [InlineData(EditorLineAction.DuplicateDown, "alpha\r\nb^ravo", "alpha\r\nbravo\r\nb^ravo")]
    [InlineData(EditorLineAction.DuplicateDown, "^uno\r\ndos\n|tres", "uno\r\ndos\n^uno\r\ndos\n|tres")]
    [InlineData(EditorLineAction.DuplicateDown, "|uno\r\ndos^", "uno\r\ndos\r\n|uno\r\ndos^")]
    [InlineData(EditorLineAction.DuplicateDown, "a\r\n^", "a\r\n\r\n^")]
    [InlineData(EditorLineAction.DuplicateDown, "^", "\n^")]
    [InlineData(EditorLineAction.Delete, "alpha\r\n|bravo\n^charlie", "alpha\r\n^charlie")]
    [InlineData(EditorLineAction.Delete, "alpha\r\n^bravo", "^alpha")]
    [InlineData(EditorLineAction.Delete, "alpha\r\n^bravo\r\n", "alpha\r\n^")]
    [InlineData(EditorLineAction.Delete, "alpha\r\n^", "^alpha")]
    [InlineData(EditorLineAction.Delete, "^alpha\r\n|", "^")]
    public void PreservesSourceAndMapsSelection(EditorLineAction action, string before, string after)
    {
        var original = Decode(before);
        var expected = Decode(after);
        var document = new TextDocument(original.Text);
        var plan = Assert.IsType<EditorLineEdit>(EditorLineEdit.Plan(document, original.Anchor, original.Caret, action));
        document.Replace(plan.Offset, plan.Before.Length, plan.After);
        Assert.Equal(expected.Text, document.Text);
        Assert.Equal(expected.Anchor, plan.Anchor);
        Assert.Equal(expected.Caret, plan.Caret);
    }

    [Theory]
    [InlineData(EditorLineAction.MoveUp, "^first\nlast")]
    [InlineData(EditorLineAction.MoveDown, "first\nlast^\n")]
    [InlineData(EditorLineAction.MoveUp, "first\nlast\n^")]
    [InlineData(EditorLineAction.MoveDown, "first\rnext^\n\nlast")]
    [InlineData(EditorLineAction.Delete, "^")]
    public void DoesNotEditAtAnEdgeOrMergeExistingMixedDelimiters(EditorLineAction action, string before)
    {
        var original = Decode(before);
        var document = new TextDocument(original.Text);
        Assert.Null(EditorLineEdit.Plan(document, original.Anchor, original.Caret, action));
        Assert.Equal(original.Text, document.Text);
    }

    private static (string Text, int Anchor, int Caret) Decode(string marked)
    {
        var caret = marked.IndexOf('^');
        var anchor = marked.IndexOf('|');
        return (marked.Replace("^", "", StringComparison.Ordinal).Replace("|", "", StringComparison.Ordinal),
            anchor < 0 ? caret : anchor - (caret < anchor ? 1 : 0), caret - (anchor >= 0 && anchor < caret ? 1 : 0));
    }
}
