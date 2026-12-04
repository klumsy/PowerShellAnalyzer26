using System.Management.Automation.Language;
using System.Text.RegularExpressions;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.App.Editor;

public sealed partial record ContextHelpSource(string Text, int CaretOffset, string? Selection)
{
    public string? Resolve() => ResolveTarget()?.Query;

    internal ContextHelpTarget? ResolveTarget()
    {
        var selected = Selection?.Trim();
        var explicitTopic = IsTopicName(selected) ? new ContextHelpTarget(selected!) : null;

        var offset = Math.Clamp(CaretOffset, 0, Text.Length);
        if (Text.Length > 131_072 || PowerShellScriptParseService.ParseGuardedEditorSource(
            PowerShellScriptParseService.MaskWorkspaceModulePreamble(Text), out var tokens, out _) is not { } script ||
            tokens.Any(token => token.Kind == TokenKind.Comment &&
            token.Extent.StartOffset <= offset && offset <= token.Extent.EndOffset))
        {
            return explicitTopic;
        }

        var command = script.FindAll(node => node is CommandAst &&
                node.Extent.StartOffset <= offset &&
                (offset < node.Extent.EndOffset ||
                    (offset == node.Extent.EndOffset && (offset == Text.Length || char.IsWhiteSpace(Text[offset])))),
                searchNestedScriptBlocks: true)
            .OfType<CommandAst>()
            .MinBy(node => node.Extent.EndOffset - node.Extent.StartOffset);
        if (command?.GetCommandName() is not { } name || !IsTopicName(name) ||
            explicitTopic is not null && !string.Equals(name, explicitTopic.Query, StringComparison.OrdinalIgnoreCase)) return explicitTopic;

        // A parameter's AST can also include a colon-attached argument. Match the flag token only.
        var token = tokens.FirstOrDefault(token => token.Kind == TokenKind.Parameter &&
            token.Extent.StartOffset <= offset && offset <= token.Extent.EndOffset);
        var parameter = token is null ? null : command.CommandElements.OfType<CommandParameterAst>()
            .FirstOrDefault(element => element.Extent.StartOffset == token.Extent.StartOffset);
        return new(explicitTopic?.Query ?? name, parameter?.ParameterName, command.CommandElements[0].Extent.StartOffset);
    }

    private static bool IsTopicName(string? value) => value is not null && TopicNamePattern().IsMatch(value);

    [GeneratedRegex(@"\A(?:[\p{L}\p{Nd}_][\p{L}\p{Nd}_.-]*\\)?(?:[\p{L}\p{Nd}_][\p{L}\p{Nd}_.-]*|[%?])\z")]
    private static partial Regex TopicNamePattern();
}

internal sealed record ContextHelpTarget(string Query, string? ParameterName = null, int? CommandOffset = null);
