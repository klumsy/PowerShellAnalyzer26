using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private CompletionItem[] CompletePausedArgumentValue(PausedCommandSlot slot, CancellationToken token)
    {
        if (slot.Value is not { } target) return [];

        try
        {
            var context = slot.Context;
            return ResolveLoadedCommand(_watchSessionState.InvokeCommand, context.InvocationName, token, out _, preferLive: true) switch
            {
                FunctionInfo function => ProjectLiteralChoices(function, context.Command, target, token),
                CmdletInfo cmdlet when SignatureMetadataSafety.IsBuiltInCmdlet(cmdlet) =>
                    ProjectEnumChoices(new(cmdlet.Name, cmdlet.ImplementingType), context.Command, target, token),
                _ => []
            };
        }
        catch (RuntimeException)
        {
            token.ThrowIfCancellationRequested();
            return [];
        }
    }

    private static CompletionItem[] ProjectLiteralChoices(FunctionInfo function, CommandAst command,
        DotSourcedLiteralValues.ValueSite target, CancellationToken token)
    {
        if (function.Definition is not { Length: <= 131_072 } definition ||
            CommandSignatureContext.ParseStaticDeclaration(definition) is not { ParamBlock: { } block } body ||
            DraftFunctionSignature.Read(body, null, token, allowLiteralValidateSet: true) is not { LiteralChoices.Count: > 0 } signature ||
            !block.Attributes.Concat(block.Parameters.SelectMany(parameter => parameter.Attributes.OfType<AttributeAst>()))
                .All(IsEngineBindingAttribute))
            return [];

        return DotSourcedLiteralValues.ProjectValues(command, target, signature, block.Parameters, function.Name, [],
            allowNamedWithPositionals: true);

        // The AST parser already restricted the spellings. Check the actual type before
        // interpreting an attribute that a class or type accelerator could shadow.
        static bool IsEngineBindingAttribute(AttributeAst attribute)
        {
            var name = attribute.TypeName.Name;
            var expected = name[(name.LastIndexOf('.') + 1)..].ToUpperInvariant() switch
            {
                "ALIAS" or "ALIASATTRIBUTE" => typeof(AliasAttribute),
                "PARAMETER" or "PARAMETERATTRIBUTE" => typeof(ParameterAttribute),
                "CMDLETBINDING" or "CMDLETBINDINGATTRIBUTE" => typeof(CmdletBindingAttribute),
                "VALIDATESET" or "VALIDATESETATTRIBUTE" => typeof(ValidateSetAttribute),
                _ => null
            };
            return expected is not null && attribute.TypeName.GetReflectionAttributeType() == expected;
        }
    }

    private static CompletionItem[] ProjectEnumChoices(CmdletInfo descriptor, CommandAst command,
        DotSourcedLiteralValues.ValueSite target, CancellationToken token)
    {
        var names = StringComparer.OrdinalIgnoreCase;
        var sets = descriptor.ParameterSets;
        var parameters = sets.SelectMany(set => set.Parameters).Where(parameter => !parameter.IsDynamic)
            .DistinctBy(parameter => parameter.Name, names).ToArray();
        var aliases = parameters.ToDictionary(parameter => parameter.Name, parameter => parameter.Aliases.ToArray(), names);
        var switches = parameters.Where(parameter => parameter.ParameterType == typeof(SwitchParameter))
            .Select(parameter => parameter.Name).ToHashSet(names);
        var binding = sets.Select(set => (IReadOnlyList<CommandSignatureParameter>)set.Parameters
            .Where(parameter => !parameter.IsDynamic)
            .Select(parameter => new CommandSignatureParameter(parameter.Name, parameter.ParameterType.Name, parameter.IsMandatory,
                parameter.Position < 0 ? null : parameter.Position, false)).ToArray()).ToArray();
        token.ThrowIfCancellationRequested();
        if (DraftArgumentBinding.FindBoundParameter(command, target.Argument, target.EmptyParameter, binding, aliases,
                switches.Contains, canProvePositions: !typeof(IDynamicParameters).IsAssignableFrom(descriptor.ImplementingType) &&
                    parameters.All(parameter => !parameter.ValueFromRemainingArguments),
                allowNamedWithPositionals: true) is not { } name ||
            Array.Find(parameters, parameter => names.Equals(parameter.Name, name)) is not { } selected ||
            selected.Attributes.Any(attribute => attribute is ValidateSetAttribute or ValidateScriptAttribute or
                ArgumentCompleterAttribute or ArgumentCompletionsAttribute))
            return [];

        var isVector = selected.ParameterType.IsSZArray;
        var element = isVector ? selected.ParameterType.GetElementType()! : selected.ParameterType;
        if (!element.IsEnum || Enum.GetNames(element) is not { Length: > 0 and <= 128 } choices ||
            !DotSourcedLiteralValues.IsSupportedArray(target, isVector, choices))
            return [];

        return DotSourcedLiteralValues.ProjectRows(target, choices, $"Value of -{name} ({element.Name})", []);
    }
}
