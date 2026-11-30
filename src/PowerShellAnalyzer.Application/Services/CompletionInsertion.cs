using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public readonly record struct CompletionInsertion(string Text, int CaretIndex)
{
    public static bool HasQuotedProviderCallPrefix(CompletionItem item) =>
        item.Kind is CompletionKind.ProviderItem or CompletionKind.ProviderContainer &&
        item.CompletionText is ['&', ' ', '\'' or '"', ..] &&
        item.CompletionText.Length >= 4 && item.CompletionText[^1] == item.CompletionText[2];

    public static CompletionInsertion Plan(CompletionItem item, int start, int replacementLength, char? followingCharacter)
    {
        var exactSpan = item.ReplacementIndex == start && item.ReplacementLength == replacementLength;
        var text = item.CompletionText;
        if (exactSpan && item.Kind == CompletionKind.ParameterValue && item.VerifiedParameterValueInsertion is { } literal)
        {
            text = literal;
        }
        if (exactSpan && item.ReuseExistingInvocationOperator && HasQuotedProviderCallPrefix(item))
        {
            text = text[2..];
        }

        // The SDK's Method row supplies an opener even if one immediately
        // follows its span. Reuse it and still place the caret inside the call.
        var reuseOpener = exactSpan && item.Kind == CompletionKind.Method && followingCharacter == '(' && text.EndsWith('(');
        return new(reuseOpener ? text[..^1] : text, start + text.Length);
    }
}
