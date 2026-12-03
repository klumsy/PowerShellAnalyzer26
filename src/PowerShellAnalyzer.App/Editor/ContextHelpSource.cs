using System.Management.Automation.Language;
using System.Text.RegularExpressions;

namespace PowerShellAnalyzer.App.Editor;

public sealed partial record ContextHelpSource(string Text, int CaretOffset, string? Selection)
{
    public string? Resolve() => ResolveTarget()?.Query;

    internal ContextHelpTarget? ResolveTarget()
    {
        var selected = Selection?.Trim();
        if (IsTopicName(selected))
        {
            return new(selected!);
        }

        var offset = Math.Clamp(CaretOffset, 0, Text.Length);
        var script = Parser.ParseInput(Text, out var tokens, out _);
        if (tokens.Any(token => token.Kind == TokenKind.Comment &&
            token.Extent.StartOffset <= offset && offset <= token.Extent.EndOffset))
        {
            return null;
        }

        var command = script.FindAll(node => node is CommandAst &&
                node.Extent.StartOffset <= offset &&
                (offset < node.Extent.EndOffset ||
                    (offset == node.Extent.EndOffset && (offset == Text.Length || char.IsWhiteSpace(Text[offset])))),
                searchNestedScriptBlocks: true)
            .OfType<CommandAst>()
            .MinBy(node => node.Extent.EndOffset - node.Extent.StartOffset);
        if (command?.GetCommandName() is not { } name || !IsTopicName(name)) return null;

        // A parameter's AST can also include a colon-attached argument. Match the flag token only.
        var token = tokens.FirstOrDefault(token => token.Kind == TokenKind.Parameter &&
            token.Extent.StartOffset <= offset && offset <= token.Extent.EndOffset);
        var parameter = token is null ? null : command.CommandElements.OfType<CommandParameterAst>()
            .FirstOrDefault(element => element.Extent.StartOffset == token.Extent.StartOffset);
        return new(name, parameter?.ParameterName);
    }

    private static bool IsTopicName(string? value) => value is not null && TopicNamePattern().IsMatch(value);

    [GeneratedRegex(@"\A(?:[\p{L}\p{Nd}_][\p{L}\p{Nd}_.-]*\\)?(?:[\p{L}\p{Nd}_][\p{L}\p{Nd}_.-]*|[%?])\z")]
    private static partial Regex TopicNamePattern();
}

internal sealed record ContextHelpTarget(string Query, string? ParameterName = null);
