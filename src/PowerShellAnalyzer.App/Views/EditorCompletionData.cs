using Avalonia.Media;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

internal sealed class EditorCompletionData : ICompletionData
{
    private readonly Func<bool>? _canInsert;

    public EditorCompletionData(CompletionItem item, Func<bool>? canInsert = null)
    {
        Candidate = new CompletionSuggestionViewModel(item);
        _canInsert = canInsert;
    }

    public CompletionSuggestionViewModel Candidate { get; }

    public IImage? Image => null;

    public string Text => Candidate.CompletionText;

    public object Content => Candidate.DisplayText;

    // The popup footer shows details instead of AvaloniaEdit's separate tooltip.
    public object? Description => null;

    public double Priority => 0;

    public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
    {
        if (_canInsert?.Invoke() == false)
        {
            return;
        }

        var offset = completionSegment.Offset;
        textArea.Document.Replace(offset, completionSegment.Length, Text);
        textArea.Caret.Offset = offset + Text.Length;
    }
}
