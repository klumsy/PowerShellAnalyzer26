using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public readonly record struct CompletionInsertion(string Text, int CaretIndex)
{
    public static CompletionInsertion Plan(CompletionItem item, int start, int replacementLength, char? followingCharacter)
    {
        var text = item.CompletionText;
        // The SDK's Method row supplies an opener even if one immediately
        // follows its span. Reuse it and still place the caret inside the call.
        var reuseOpener = item.Kind == CompletionKind.Method && item.ReplacementIndex == start &&
            item.ReplacementLength == replacementLength && followingCharacter == '(' && text.EndsWith('(');
        return new(reuseOpener ? text[..^1] : text, start + text.Length);
    }
}
