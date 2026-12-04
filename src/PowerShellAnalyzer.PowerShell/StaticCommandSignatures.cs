using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class StaticCommandSignatures
{
    private static readonly StringComparer NameComparer = StringComparer.OrdinalIgnoreCase;

    public static CommandSignatureHelp? Project(
        CommandInfo command, CommandSignatureContext context, CancellationToken cancellationToken)
    {
        if (!SignatureMetadataSafety.CanRead(command, out var acceptsUnmappedArguments))
        {
            return null;
        }

        // These are live CommandInfo objects, not Get-Command copies containing argument lists.
        var sets = command.ParameterSets;
        var parameters = sets.SelectMany(static set => set.Parameters)
            .Where(static parameter => !parameter.IsDynamic)
            .DistinctBy(static parameter => parameter.Name, NameComparer)
            .ToArray();
        var draft = ReadArguments(context, parameters.Select(ToBindingParameter).ToArray());
        var compatible = new List<CommandSignatureSet>();

        foreach (var set in sets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var members = set.Parameters.Where(static parameter => !parameter.IsDynamic).ToArray();
            if (!draft.BoundNames.All(name => members.Any(parameter => NameComparer.Equals(parameter.Name, name))) ||
                draft.HasDuplicate)
            {
                continue;
            }

            var active = draft.ActiveName;
            if (!draft.PositionUnknown && !TryReadPositions(
                members.Select(ToBindingParameter).ToArray(), draft, context, acceptsUnmappedArguments, ref active))
            {
                continue;
            }

            var models = members.OrderBy(static parameter => parameter.Position < 0 ? int.MaxValue : parameter.Position)
                .ThenByDescending(static parameter => parameter.IsMandatory)
                .ThenBy(static parameter => parameter.Name, NameComparer)
                .Select(static parameter => new CommandSignatureParameter(
                    parameter.Name, DisplayType(parameter.ParameterType), parameter.IsMandatory,
                    parameter.Position < 0 ? null : parameter.Position,
                    parameter.ValueFromPipeline || parameter.ValueFromPipelineByPropertyName))
                .ToArray();

            compatible.Add(new CommandSignatureSet(set.Name, FormatSyntax(command.Name, models), set.IsDefault, active, models));
        }

        if (compatible.Count == 0)
        {
            return null;
        }

        var selected = compatible.FindIndex(static set => set.IsDefault);
        return new CommandSignatureHelp(command.Name, context.InvocationName,
            string.IsNullOrEmpty(command.ModuleName) ? null : command.ModuleName,
            compatible.AsReadOnly(), Math.Max(0, selected))
        {
            InvocationStartOffset = context.Command.Extent.StartOffset,
            InvocationNameEndOffset = context.Command.CommandElements[0].Extent.EndOffset
        };
    }

    public static CommandSignatureHelp? ProjectDraft(
        string name, DraftFunctionSignature signature, CommandSignatureContext context) =>
        ProjectDeclaration(name, signature, context, moduleName: null, CommandSignatureSource.EditorDraft);

    public static CommandSignatureHelp? ProjectDeclaration(string name, DraftFunctionSignature signature,
        CommandSignatureContext context, string? moduleName, CommandSignatureSource source)
    {
        BindingParameter Bind(CommandSignatureParameter parameter) => new(parameter.Name,
            parameter.TypeName == nameof(SwitchParameter), parameter.Position, signature.Aliases[parameter.Name]);

        var parameters = signature.Sets.SelectMany(static set => set.Parameters)
            .DistinctBy(static parameter => parameter.Name, NameComparer).Select(Bind).ToArray();
        var draft = ReadArguments(context, parameters, signature.IsAdvanced);
        if (draft.HasDuplicate)
        {
            return null;
        }

        var compatible = new List<CommandSignatureSet>();
        foreach (var set in signature.Sets)
        {
            var active = draft.ActiveName;
            if (!draft.BoundNames.All(bound => set.Parameters.Any(parameter => NameComparer.Equals(parameter.Name, bound))) ||
                !draft.PositionUnknown &&
                !TryReadPositions(set.Parameters.Select(Bind).ToArray(), draft, context, !signature.IsAdvanced, ref active))
            {
                continue;
            }

            compatible.Add(new(set.Name, FormatSyntax(name, set.Parameters), set.IsDefault, active, set.Parameters));
        }

        return compatible.Count == 0 ? null : new(name, context.InvocationName, moduleName, compatible.AsReadOnly(),
            Math.Max(0, compatible.FindIndex(static set => set.IsDefault)), source)
        {
            InvocationStartOffset = context.Command.Extent.StartOffset,
            InvocationNameEndOffset = context.Command.CommandElements[0].Extent.EndOffset
        };
    }

    private static BindingParameter ToBindingParameter(CommandParameterInfo parameter) =>
        new(parameter.Name, parameter.ParameterType == typeof(SwitchParameter),
            parameter.Position < 0 ? null : parameter.Position, parameter.Aliases,
            parameter.ValueFromRemainingArguments);

    private static DraftArguments ReadArguments(
        CommandSignatureContext context, BindingParameter[] parameters, bool draftAdvanced = false)
    {
        var draft = new DraftArguments { PositionUnknown = context.CompletionParameterStart.HasValue };
        var elements = context.Command.CommandElements;
        var endOfParameters = false;
        for (var i = 1; i < elements.Count; i++)
        {
            var element = elements[i];
            if (element is VariableExpressionAst { Splatted: true })
            {
                draft.PositionUnknown = true;
                continue;
            }

            if (!endOfParameters && element is CommandParameterAst named)
            {
                if (named.Extent.StartOffset == context.CompletionParameterStart) continue;
                if (named.Extent.Text == "--")
                {
                    endOfParameters = true;
                    draft.SuppressPositionalHighlight = named.Extent.StartOffset <= context.Caret &&
                        context.Caret <= named.Extent.EndOffset;
                    continue;
                }

                var match = ResolveParameter(parameters, named.ParameterName, draftAdvanced);
                if (match is null)
                {
                    // A partial, ambiguous, or dynamic option may consume the next argument.
                    draft.PositionUnknown = true;
                    continue;
                }

                draft.HasDuplicate |= !draft.BoundNames.Add(match.Name);
                var activeEnd = named.Extent.EndOffset;
                var waitingForValue = false;
                if (named.Argument is null && !match.IsSwitch)
                {
                    if (i + 1 < elements.Count && elements[i + 1] is not
                        (CommandParameterAst or VariableExpressionAst { Splatted: true }))
                    {
                        activeEnd = elements[++i].Extent.EndOffset;
                    }
                    else
                    {
                        activeEnd = i + 1 < elements.Count ? elements[i + 1].Extent.StartOffset : int.MaxValue;
                        waitingForValue = true;
                    }
                }

                if (named.Extent.StartOffset <= context.Caret &&
                    (context.Caret < activeEnd || !waitingForValue &&
                     (context.Caret == activeEnd || context.PendingArrayEnd == activeEnd)))
                {
                    draft.ActiveName = match.Name;
                }

                continue;
            }

            if (!endOfParameters && element is StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord, Value: "-" } &&
                element.Extent.StartOffset <= context.Caret && context.Caret <= element.Extent.EndOffset)
            {
                draft.PositionUnknown = true;
                continue;
            }

            draft.Positional.Add(element);
        }

        return draft;
    }

    private static BindingParameter? ResolveParameter(BindingParameter[] parameters, string name, bool draftAdvanced)
    {
        var exact = Array.Find(parameters, parameter => NameComparer.Equals(parameter.Name, name));
        if (exact is not null)
        {
            return exact;
        }

        exact = Array.Find(parameters, parameter => parameter.Aliases.Contains(name, NameComparer));
        if (exact is not null)
        {
            return exact;
        }

        // Draft cards contain declared parameters only, but engine-added names
        // and aliases can still make a would-be declaration prefix ambiguous.
        if (draftAdvanced && DraftFunctionSignature.CouldMatchCommonParameter(name))
        {
            return null;
        }

        // Abbreviations are resolved across the command, not independently in each set.
        return parameters.Where(parameter => parameter.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase) ||
                parameter.Aliases.Any(alias => alias.StartsWith(name, StringComparison.OrdinalIgnoreCase)))
            .Take(2).ToArray() is [var only] ? only : null;
    }

    private static bool TryReadPositions(BindingParameter[] members, DraftArguments draft,
        CommandSignatureContext context, bool acceptsUnmappedArguments, ref string? active)
    {
        // PowerShell binds all named arguments before stepping through the remaining
        // positional parameters. Gaps in declared positions do not consume arguments.
        var unbound = members.Where(parameter => !draft.BoundNames.Contains(parameter.Name)).ToArray();
        var positions = unbound.Where(static parameter => parameter.Position is not null)
            .GroupBy(static parameter => parameter.Position).OrderBy(static group => group.Key).ToArray();
        var remaining = unbound.Where(static parameter => parameter.ValueFromRemainingArguments).Take(2).ToArray();
        var caretPosition = -1;
        var gapPosition = 0;
        for (var i = 0; i < draft.Positional.Count; i++)
        {
            var extent = draft.Positional[i].Extent;
            if (extent.StartOffset <= context.Caret &&
                (context.Caret <= extent.EndOffset || context.PendingArrayEnd == extent.EndOffset))
            {
                caretPosition = i;
            }

            if (extent.EndOffset < context.Caret)
            {
                gapPosition++;
            }
        }

        if (draft.Positional.Count > positions.Length && remaining.Length == 0 && !acceptsUnmappedArguments)
        {
            return false;
        }

        if (active is null && !draft.SuppressPositionalHighlight &&
            context.Caret > context.Command.CommandElements[0].Extent.EndOffset)
        {
            var index = caretPosition < 0 ? gapPosition : caretPosition;
            if (positions.Take(index + 1).Any(static group => group.Skip(1).Any()))
            {
                return true;
            }

            if (index < positions.Length)
            {
                active = positions[index].First().Name;
            }
            else if (remaining is [var tail] && (tail.Position is null || NameComparer.Equals(positions[^1].First().Name, tail.Name)))
            {
                active = tail.Name;
            }
        }

        return true;
    }

    internal static string FormatSyntax(string name, CommandSignatureParameter[] parameters)
    {
        var groupCommon = Cmdlet.CommonParameters.All(common =>
            parameters.Any(parameter => NameComparer.Equals(common, parameter.Name)));
        var parts = new List<string> { name };
        foreach (var parameter in parameters)
        {
            if (groupCommon && Cmdlet.CommonParameters.Contains(parameter.Name))
            {
                continue;
            }

            var spelling = "-" + parameter.Name;
            var body = parameter.TypeName == nameof(SwitchParameter) ? spelling :
                (parameter.Position is null ? spelling : $"[{spelling}]") + $" <{parameter.TypeName}>";
            parts.Add(parameter.IsMandatory ? body : $"[{body}]");
        }

        if (groupCommon)
        {
            parts.Add("[<CommonParameters>]");
        }

        return string.Join(' ', parts);
    }

    private static string DisplayType(Type type) =>
        type.IsArray ? DisplayType(type.GetElementType()!) + "[" + new string(',', type.GetArrayRank() - 1) + "]" :
        type.IsGenericType ? type.Name.Split('`')[0] + "[" + string.Join(", ", type.GetGenericArguments().Select(DisplayType)) + "]" :
        type.Name;

    private sealed record BindingParameter(string Name, bool IsSwitch, int? Position, IReadOnlyList<string> Aliases,
        bool ValueFromRemainingArguments = false);

    private sealed class DraftArguments
    {
        public HashSet<string> BoundNames { get; } = new(NameComparer);
        public List<CommandElementAst> Positional { get; } = [];
        public string? ActiveName { get; set; }
        public bool PositionUnknown { get; set; }
        public bool SuppressPositionalHighlight { get; set; }
        public bool HasDuplicate { get; set; }
    }
}
