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
    private readonly Func<Func<bool>>? _captureVerifiedInsertionContext;

    public EditorCompletionData(CompletionItem item, Func<bool>? canInsert = null, bool exactCandidateRange = false,
        Action? onMethodInserted = null, Func<Func<bool>>? captureVerifiedInsertionContext = null)
    {
        Candidate = new CompletionSuggestionViewModel(item);
        _canInsert = canInsert;
        _exactCandidateRange = exactCandidateRange;
        _onMethodInserted = onMethodInserted;
        _captureVerifiedInsertionContext = captureVerifiedInsertionContext;
    }

    public CompletionSuggestionViewModel Candidate { get; }

    public IImage? Image => null;

    public string Text => Candidate.CompletionText;

    public object Content => Candidate.DisplayText;

    // The popup footer shows details instead of AvaloniaEdit's separate tooltip.
    public object? Description => null;

    public double Priority => 0;

    public async void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
    {
        if (_canInsert?.Invoke() == false)
        {
            return;
        }

        var offset = completionSegment.Offset;
        var length = completionSegment.Length;
        var document = textArea.Document;
        var witness = Candidate.Item.SourceDiskWitness;
        var exactRange = _exactCandidateRange || witness is not null;
        if (exactRange && (offset != Candidate.Item.ReplacementIndex || length != Candidate.Item.ReplacementLength))
        {
            return;
        }
        if (witness is not null)
        {
            var canApply = _captureVerifiedInsertionContext?.Invoke();
            var version = document.Version;
            if (canApply is null || !await witness.IsCurrentAsync(CancellationToken.None) || !canApply() ||
                !ReferenceEquals(textArea.Document, document) || !ReferenceEquals(document.Version, version))
                return;
        }

        var insertion = exactRange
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
