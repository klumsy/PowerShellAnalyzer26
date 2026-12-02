using System.Management.Automation;
using System.Management.Automation.Language;
using Microsoft.PowerShell.Commands;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class CalculatedPipelineCompletion
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public static CompletionItem[] CompleteIfMissing(string source, int caret, CompletionItem[] baseline,
        Func<string, Func<string, bool>, CommandInfo?> resolveLoaded, CancellationToken cancellationToken)
    {
        if (baseline.Length != 0 || source.Length > 32_768 || caret <= 0 || caret > source.Length ||
            !char.IsLetterOrDigit(source[caret - 1]) && source[caret - 1] != '_' ||
            !source.AsSpan(0, caret).Contains('|') ||
            !source.AsSpan(0, caret).Contains("@{", StringComparison.Ordinal))
        {
            return baseline;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (PowerShellScriptParseService.ParseGuardedEditorSource(source, out _, out var errors) is not { } script ||
            errors.Length != 0 ||
            script.Find(node => node is StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } word &&
                word.Extent.StartOffset < caret && caret <= word.Extent.EndOffset &&
                word.Extent.Text == word.Value && IsIdentifier(word.Value), searchNestedScriptBlocks: true)
                is not StringConstantExpressionAst target ||
            FindConsumer(target) is not { } use ||
            use.Command.Parent is not PipelineAst pipeline)
        {
            return baseline;
        }

        var stage = pipeline.PipelineElements.IndexOf(use.Command);
        if (stage < 2 || pipeline.PipelineElements[stage - 1] is not CommandAst projection ||
            GetCommandName(projection) is not { } projectionName ||
            GetCommandName(use.Command) is not { } consumerName ||
            ReadCalculatedNames(projection) is not { Length: > 0 } labels)
        {
            return baseline;
        }

        var declarations = script.FindAll(static node => node is FunctionDefinitionAst, searchNestedScriptBlocks: true)
            .Cast<FunctionDefinitionAst>().Select(CommandSignatureContext.UnqualifiedName).ToHashSet(Names);
        bool IsDraftName(string name) => declarations.Contains(name[(name.LastIndexOf('\\') + 1)..]);
        cancellationToken.ThrowIfCancellationRequested();
        if (resolveLoaded(projectionName, IsDraftName) is not CmdletInfo projectionCmdlet ||
            projectionCmdlet.ImplementingType != typeof(SelectObjectCommand) ||
            resolveLoaded(consumerName, IsDraftName) is not CmdletInfo consumerCmdlet ||
            !SupportsConsumer(consumerCmdlet.ImplementingType, use))
        {
            return baseline;
        }

        var start = target.Extent.StartOffset;
        var prefix = source[start..caret];
        return labels.Where(label => label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Order(Names)
            .Select(label => new CompletionItem(
                IsIdentifier(label) ? label : $"'{CodeGeneration.EscapeSingleQuotedStringContent(label)}'",
                label, "Calculated property from Select-Object", start, target.Extent.EndOffset - start,
                CompletionKind.Property)).ToArray();
    }

    internal static Consumer? FindConsumer(StringConstantExpressionAst target)
    {
        if (target.Parent is MemberExpressionAst { Static: false, Expression: VariableExpressionAst variable } member &&
            member is not InvokeMemberExpressionAst && ReferenceEquals(member.Member, target) &&
            variable.VariablePath.IsUnqualified && (Names.Equals(variable.VariablePath.UserPath, "_") ||
                Names.Equals(variable.VariablePath.UserPath, "PSItem")))
        {
            // A single expression (or literal comparison) in the consumer's
            // own block leaves no preceding statement to change the pipeline item.
            var clause = member.Parent is BinaryExpressionAst comparison &&
                ReferenceEquals(comparison.Left, member) && comparison.Right is ConstantExpressionAst
                ? comparison.Parent : member.Parent;
            if (clause is not CommandExpressionAst { Parent: PipelineAst { Parent: NamedBlockAst block } bodyPipeline } body ||
                body.Redirections.Count != 0 || bodyPipeline.PipelineElements.Count != 1 ||
                block is not
                {
                    Unnamed: true, Traps: null or { Count: 0 }, Statements: [_],
                    Parent: ScriptBlockAst
                    {
                        ParamBlock: null, BeginBlock: null, ProcessBlock: null, DynamicParamBlock: null, CleanBlock: null,
                        Parent: ScriptBlockExpressionAst argument
                    } scriptBlock
                } ||
                !ReferenceEquals(scriptBlock.EndBlock, block))
            {
                return null;
            }

            return FindArgumentUse(argument, isMember: true);
        }

        return FindArgumentUse(target, isMember: false);
    }

    private static Consumer? FindArgumentUse(ExpressionAst expression, bool isMember)
    {
        var command = expression.Parent switch
        {
            CommandAst direct => direct,
            CommandParameterAst { Parent: CommandAst attached } => attached,
            _ => null
        };
        return command is not null && ReadSingleArgument(command) is { } argument && ReferenceEquals(argument.Value, expression)
            ? new Consumer(command, argument.Parameter, isMember) : null;
    }

    private static string? GetCommandName(CommandAst command) =>
        command.InvocationOperator is TokenKind.Unknown or TokenKind.Ampersand && command.Redirections.Count == 0 &&
        command.CommandElements[0] is StringConstantExpressionAst &&
        command.GetCommandName() is { } name && CommandSignatureContext.IsCommandName(name) ? name : null;

    private static Argument? ReadSingleArgument(CommandAst command) => command.CommandElements switch
    {
        [_, CommandParameterAst { Argument: { } value } parameter] => new(parameter.ParameterName, value),
        [_, CommandParameterAst { Argument: null } parameter, ExpressionAst value] => new(parameter.ParameterName, value),
        [_, ExpressionAst value] => new(null, value),
        _ => null
    };

    internal static bool SupportsConsumer(Type type, Consumer use)
    {
        if (use.IsMember)
        {
            return (type == typeof(WhereObjectCommand) && (use.Parameter is null || Names.Equals(use.Parameter, "FilterScript"))) ||
                (type == typeof(ForEachObjectCommand) && (use.Parameter is null || Names.Equals(use.Parameter, "Process")));
        }

        return (Names.Equals(use.Parameter, "Property") && (type == typeof(SortObjectCommand) ||
                type == typeof(GroupObjectCommand) || type == typeof(WhereObjectCommand) || type == typeof(MeasureObjectCommand))) ||
            (Names.Equals(use.Parameter, "ExpandProperty") && type == typeof(SelectObjectCommand)) ||
            (Names.Equals(use.Parameter, "MemberName") && type == typeof(ForEachObjectCommand));
    }

    private static string[]? ReadCalculatedNames(CommandAst command)
    {
        if (ReadSingleArgument(command) is not { } argument ||
            argument.Parameter is not null && !Names.Equals(argument.Parameter, "Property"))
        {
            return null;
        }

        var names = new HashSet<string>(Names);
        var calculated = new List<string>();
        IEnumerable<ExpressionAst> selectors = argument.Value is ArrayLiteralAst array ? array.Elements : [argument.Value];
        foreach (var selector in selectors)
        {
            var name = selector switch
            {
                HashtableAst table => ReadCalculatedName(table),
                StringConstantExpressionAst literal => literal.Value,
                _ => null
            };
            if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl) || name.IndexOfAny(['*', '?', '[', ']']) >= 0 ||
                !names.Add(name))
            {
                return null;
            }
            if (selector is HashtableAst)
            {
                calculated.Add(name);
            }
        }
        return calculated.ToArray();
    }

    private static string? ReadCalculatedName(HashtableAst table)
    {
        // Bind only documented full or conventional single-letter keys. The
        // expression node establishes the selector shape; never inspect its value or run it.
        string? label = null;
        var expression = false;
        if (table.KeyValuePairs.Count != 2)
        {
            return null;
        }
        foreach (var (key, value) in table.KeyValuePairs)
        {
            if (key is not StringConstantExpressionAst spelling ||
                value is not PipelineAst { PipelineElements: [CommandExpressionAst { Redirections.Count: 0 } item] })
            {
                return null;
            }
            switch (spelling.Value.ToUpperInvariant())
            {
                case "N" or "NAME" or "L" or "LABEL" when label is null && item.Expression is StringConstantExpressionAst name:
                    label = name.Value;
                    break;
                case "E" or "EXPRESSION" when !expression && item.Expression is ScriptBlockExpressionAst or StringConstantExpressionAst:
                    expression = true;
                    break;
                default:
                    return null;
            }
        }
        return expression ? label : null;
    }

    private static bool IsIdentifier(string value) =>
        value.Length > 0 && (char.IsLetter(value[0]) || value[0] == '_') &&
        value.All(static ch => char.IsLetterOrDigit(ch) || ch == '_');

    internal sealed record Consumer(CommandAst Command, string? Parameter, bool IsMember);
    private sealed record Argument(string? Parameter, ExpressionAst Value);
}
