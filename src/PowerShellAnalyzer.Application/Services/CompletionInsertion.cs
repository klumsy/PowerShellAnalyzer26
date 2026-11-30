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
        if (exactSpan && item.SeparateFollowingArgument && followingCharacter is { } next &&
            !char.IsWhiteSpace(next) && !EndsWithArgumentSeparator(text))
        {
            // Leave the caret at the end of the completed value, before the generated space.
            return new(text + " ", start + text.Length);
        }

        // The SDK's Method row supplies an opener even if one immediately
        // follows its span. Reuse it and still place the caret inside the call.
        var reuseOpener = exactSpan && item.Kind == CompletionKind.Method && followingCharacter == '(' && text.EndsWith('(');
        return new(reuseOpener ? text[..^1] : text, start + text.Length);
    }

    private static bool EndsWithArgumentSeparator(string text)
    {
        if (text is not [.., ' ' or '\t'])
        {
            return false;
        }

        var escapes = 0;
        for (var i = text.Length - 2; i >= 0 && text[i] == '`'; i--)
        {
            escapes++;
        }
        return (escapes & 1) == 0;
    }
}
