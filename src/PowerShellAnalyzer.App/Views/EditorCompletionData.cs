using Avalonia.Media;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.Views;

internal sealed class EditorCompletionData : ICompletionData
{
    private readonly Func<bool>? _canInsert;
    private readonly bool _exactCandidateRange;
    private readonly Action? _onMethodInserted;

    public EditorCompletionData(CompletionItem item, Func<bool>? canInsert = null, bool exactCandidateRange = false,
        Action? onMethodInserted = null)
    {
        Candidate = new CompletionSuggestionViewModel(item);
        _canInsert = canInsert;
        _exactCandidateRange = exactCandidateRange;
        _onMethodInserted = onMethodInserted;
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
        var length = completionSegment.Length;
        var document = textArea.Document;
        if (_exactCandidateRange && (offset != Candidate.Item.ReplacementIndex || length != Candidate.Item.ReplacementLength))
        {
            return;
        }
        var insertion = _exactCandidateRange
            ? CompletionInsertion.Plan(Candidate.Item, offset, length,
                offset + length < document.TextLength ? document.GetCharAt(offset + length) : null)
            : CompletionInsertion.Plan(Candidate.Item, offset, length, document.TextLength, document.GetCharAt);
        document.Replace(offset, length + insertion.FollowingCharactersToReplace, insertion.Text);
        textArea.Caret.Offset = insertion.CaretIndex;
        if (Candidate.Item.Kind == CompletionKind.Method && Candidate.Item.CompletionText.EndsWith('('))
        {
            _onMethodInserted?.Invoke();
        }
    }
}
