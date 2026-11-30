using Avalonia.Media;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

internal sealed class EditorCompletionData : ICompletionData
{
    public EditorCompletionData(CompletionItem item)
    {
        Item = item;
    }

    public CompletionItem Item { get; }

    public IImage? Image => null;

    public string Text => Item.CompletionText;

    public object Content => string.IsNullOrWhiteSpace(Item.ListItemText) ? Item.CompletionText : Item.ListItemText;

    public object Description => Item.ToolTip;

    public double Priority => 0;

    public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
    {
        var offset = completionSegment.Offset;
        textArea.Document.Replace(offset, completionSegment.Length, Item.CompletionText);
        textArea.Caret.Offset = offset + Item.CompletionText.Length;
    }
}
