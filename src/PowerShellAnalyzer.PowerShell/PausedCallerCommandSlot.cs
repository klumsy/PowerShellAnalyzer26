using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal sealed record PausedCallerCommandSlot(CommandSignatureContext Context, int Start, int Length, string Prefix, bool IsParameter)
{
    public static PausedCallerCommandSlot? Find(string text, int caret)
    {
        if (text.Length is 0 or > 32_768 || (uint)caret > (uint)text.Length ||
            !CommandSignatureContext.CanParseWithoutDiscovery(text) ||
            CommandSignatureContext.Find(text, caret, includeDraft: false) is not { } context)
            return null;

        var elements = context.Command.CommandElements;
        var first = elements[0].Extent;
        if (elements[0] is StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } &&
            first.StartOffset < caret && caret <= first.EndOffset)
            return new(context, first.StartOffset, first.EndOffset - first.StartOffset, text[first.StartOffset..caret], false);

        foreach (var argument in elements.Skip(1))
        {
            if (argument.Extent.StartOffset >= caret) break;
            var start = argument.Extent.StartOffset;
            if (argument.Extent.Text == "--") break;
            if (argument is not CommandParameterAst &&
                argument is not StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord, Value: "-" })
                continue;

            var end = argument.Extent.EndOffset;
            var colon = text.AsSpan(start, end - start).IndexOf(':');
            if (colon >= 0) end = start + colon;
            if (caret <= end && text[start] == '-')
                return new(context, start, end - start, text[(start + 1)..caret], true);
        }
        return null;
    }
}
