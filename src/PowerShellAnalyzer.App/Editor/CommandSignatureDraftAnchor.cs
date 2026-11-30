using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Editor;

internal sealed record CommandSignatureDraftAnchor(string Text, int Start, int NameEnd, string Invocation)
{
    internal static CommandSignatureDraftAnchor? Create(string text, CommandSignatureHelp help)
    {
        var invocation = help.InvocationName ?? help.CommandName;
        if (invocation.Length == 0 || help.InvocationStartOffset is not int start || start < 0 || start >= text.Length)
        {
            return null;
        }
        var nameEnd = help.InvocationNameEndOffset ?? (text.AsSpan(start).StartsWith(invocation, StringComparison.OrdinalIgnoreCase)
            ? start + invocation.Length : start);
        return nameEnd > start && nameEnd <= text.Length ? new(text, start, nameEnd, invocation) : null;
    }

    internal CommandSignatureDraftAnchor? Rebase(string edited)
    {
        if (edited == Text)
        {
            return this;
        }

        var sharedLength = Math.Min(Text.Length, edited.Length);
        var prefix = 0;
        while (prefix < sharedLength && Text[prefix] == edited[prefix])
        {
            prefix++;
        }
        var suffix = 0;
        while (suffix < sharedLength && Text[^(suffix + 1)] == edited[^(suffix + 1)])
        {
            suffix++;
        }

        // Repeated text can admit several equivalent edit positions. All must be on the same side of the token.
        var earliestStart = Math.Min(prefix, sharedLength - suffix);
        var latestOldEnd = Text.Length - Math.Min(suffix, sharedLength - prefix);
        if (earliestStart >= NameEnd)
        {
            return this with { Text = edited };
        }
        if (latestOldEnd <= Start)
        {
            var delta = edited.Length - Text.Length;
            return this with { Text = edited, Start = Start + delta, NameEnd = NameEnd + delta };
        }
        return null;
    }

    internal bool Matches(CommandSignatureDraftAnchor? other) => other is not null &&
        other.Start == Start && other.NameEnd == NameEnd &&
        string.Equals(other.Invocation, Invocation, StringComparison.OrdinalIgnoreCase);
}
