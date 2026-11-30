using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public readonly record struct CompletionInsertion(string Text, int CaretIndex, int FollowingCharactersToReplace = 0)
{
    public static bool HasQuotedProviderCallPrefix(CompletionItem item) =>
        item.Kind is CompletionKind.ProviderItem or CompletionKind.ProviderContainer &&
        item.CompletionText is ['&', ' ', '\'' or '"', ..] &&
        item.CompletionText.Length >= 4 && item.CompletionText[^1] == item.CompletionText[2];

    public static CompletionInsertion Plan(CompletionItem item, int start, int replacementLength,
        int sourceLength, Func<int, char> getCharacter)
    {
        var end = start + replacementLength;
        var following = end < sourceLength ? getCharacter(end) : (char?)null;
        if (following is ' ' or '\t' && SuppliesMethodOpener(item, start, replacementLength))
        {
            var opener = end + 1;
            while (opener < sourceLength && getCharacter(opener) is ' ' or '\t')
            {
                opener++;
            }
            if (opener < sourceLength && getCharacter(opener) == '(')
            {
                // Join the method to the supplied opener without rewriting its arguments.
                return new(item.CompletionText[..^1], start + item.CompletionText.Length, opener - end);
            }
        }

        return Plan(item, start, replacementLength, following);
    }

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
        var reuseOpener = followingCharacter == '(' && SuppliesMethodOpener(item, start, replacementLength);
        return new(reuseOpener ? text[..^1] : text, start + text.Length);
    }

    private static bool SuppliesMethodOpener(CompletionItem item, int start, int length) =>
        item.ReplacementIndex == start && item.ReplacementLength == length && item.Kind == CompletionKind.Method &&
        item.CompletionText.EndsWith('(');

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
