using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal sealed record DraftFunctionSignature(
    IReadOnlyList<DraftFunctionSignature.ParameterSet> Sets,
    IReadOnlyDictionary<string, string[]> Aliases,
    bool IsAdvanced)
{
    private const string AllSets = "__AllParameterSets";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly string[] CommonParameterAliases =
        ["vb", "db", "ea", "wa", "infa", "proga", "ev", "wv", "iv", "ov", "ob", "pv"];

    public bool CanProvePositionalBindings { get; private init; }
    public IReadOnlyDictionary<string, string[]> LiteralChoices { get; private init; } =
        new Dictionary<string, string[]>(Names);
    public IReadOnlySet<string> LiteralHintParameters { get; private init; } = new HashSet<string>(Names);
    private IReadOnlySet<string> SwitchParameterNames { get; init; } = new HashSet<string>(Names);

    public bool IsSwitchParameter(string name) => SwitchParameterNames.Contains(name);

    // These spellings describe syntax, not resolved types. Never ask the AST for
    // StaticType or compile a script block just to read a draft declaration.
    private static readonly Dictionary<string, string> BuiltInTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["bool"] = nameof(Boolean), ["byte"] = nameof(Byte), ["char"] = nameof(Char),
        ["datetime"] = nameof(DateTime), ["decimal"] = nameof(Decimal), ["double"] = nameof(Double),
        ["float"] = nameof(Single), ["int"] = nameof(Int32), ["long"] = nameof(Int64),
        ["object"] = nameof(Object), ["short"] = nameof(Int16), ["string"] = nameof(String),
        ["switch"] = nameof(SwitchParameter)
    };

    public static DraftFunctionSignature? Read(FunctionDefinitionAst definition, CancellationToken cancellationToken,
        Func<TypeName, string?>? describeDeclaredType = null, bool allowLiteralValidateSet = false, bool allowLiteralHints = false) =>
        Read(definition.Body, definition.Parameters, cancellationToken, describeDeclaredType, allowLiteralValidateSet, allowLiteralHints);

    public static DraftFunctionSignature? Read(ScriptBlockAst body, IEnumerable<ParameterAst>? inlineParameters,
        CancellationToken cancellationToken, Func<TypeName, string?>? describeDeclaredType = null, bool allowLiteralValidateSet = false,
        bool allowLiteralHints = false)
    {
        var paramBlock = body.ParamBlock;
        if (body.DynamicParamBlock is not null || body.Attributes.Count > 0 ||
            paramBlock is not null && inlineParameters is not null)
        {
            return null;
        }

        var isAdvanced = false;
        var positionalBinding = true;
        string? defaultSet = null;
        if (paramBlock?.Attributes is { Count: > 0 } attributes)
        {
            if (attributes is not [var binding] || !IsAttribute(binding, "CmdletBinding") ||
                binding.PositionalArguments.Count != 0 || !UniqueArguments(binding))
            {
                return null;
            }

            isAdvanced = true;
            foreach (var argument in binding.NamedArguments)
            {
                switch (argument.ArgumentName.ToUpperInvariant())
                {
                    case "DEFAULTPARAMETERSETNAME" when ReadString(argument) is { } name &&
                        !string.IsNullOrWhiteSpace(name) && !Names.Equals(name, AllSets):
                        defaultSet = name;
                        break;
                    case "POSITIONALBINDING" when ReadBoolean(argument) is { } enabled:
                        positionalBinding = enabled;
                        break;
                    default:
                        return null;
                }
            }
        }

        var parameters = new List<DeclaredParameter>();
        var spellings = new HashSet<string>(Names);
        foreach (var ast in (paramBlock?.Parameters ?? inlineParameters) ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            var parameter = ReadParameter(ast, describeDeclaredType, allowLiteralValidateSet, allowLiteralHints);
            if (parameter is null || !spellings.Add(parameter.Name) || !parameter.Aliases.All(spellings.Add))
            {
                return null;
            }

            parameters.Add(parameter);
            isAdvanced |= parameter.Bindings.Count != 0;
        }

        if (isAdvanced && spellings.Any(spelling =>
            Cmdlet.CommonParameters.Contains(spelling) || CommonParameterAliases.Contains(spelling, Names)))
        {
            return null;
        }

        var namedSets = parameters.SelectMany(static parameter => parameter.Bindings.Keys)
            .Where(static name => name != AllSets).Distinct(StringComparer.Ordinal).ToList();
        // Different casing can produce a separate runtime set. Don't guess at intent.
        if (namedSets.Count > 32 || namedSets.Distinct(Names).Count() != namedSets.Count ||
            defaultSet is not null && namedSets.Count != 0 && !namedSets.Contains(defaultSet, StringComparer.Ordinal))
        {
            return null;
        }

        // An explicit position or any named Parameter set disables the compiler's
        // automatic positions everywhere, even in a different set.
        var hasExplicitPositions = parameters.Any(static parameter =>
            parameter.Bindings.Values.Any(static binding => binding.Position is not null));
        var inferPositions = positionalBinding && namedSets.Count == 0 && !hasExplicitPositions;
        if (namedSets.Count == 0)
        {
            namedSets.Add(defaultSet ?? AllSets);
        }

        var sets = new List<ParameterSet>(namedSets.Count);
        foreach (var set in namedSets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var models = new List<CommandSignatureParameter>(parameters.Count);
            var occupied = new HashSet<int>();
            var nextPosition = 0;
            foreach (var parameter in parameters)
            {
                if (!parameter.Bindings.TryGetValue(set, out var binding) &&
                    !parameter.Bindings.TryGetValue(AllSets, out binding) &&
                    parameter.Bindings.Count != 0)
                {
                    continue;
                }

                var position = inferPositions && !parameter.Type.IsSwitch
                    ? nextPosition++ : binding.Position;
                if (position is int index && !occupied.Add(index))
                {
                    return null;
                }

                models.Add(new(parameter.Name, parameter.Type.DisplayName, binding.Mandatory, position, binding.Pipeline));
            }

            sets.Add(new(set, set == defaultSet || !isAdvanced, isAdvanced
                ? models.OrderBy(static parameter => parameter.Position ?? int.MaxValue).ToArray()
                : models.ToArray()));
        }

        return new(sets, parameters.ToDictionary(static parameter => parameter.Name,
            static parameter => parameter.Aliases, Names), isAdvanced)
        {
            // Implicit positions are compiler-assigned in the single unnamed set only.
            // For explicit positions, exclude mixed metadata: runtime binding can
            // use an all-sets position absent from a specific set's metadata.
            CanProvePositionalBindings = inferPositions || (hasExplicitPositions && parameters.All(static parameter =>
                parameter.Bindings.Count <= 1 || !parameter.Bindings.ContainsKey(AllSets))),
            SwitchParameterNames = parameters.Where(static parameter => parameter.Type.IsSwitch)
                .Select(static parameter => parameter.Name).ToHashSet(Names),
            LiteralChoices = parameters.Where(static parameter => parameter.Choices is not null).ToDictionary(
                static parameter => parameter.Name, static parameter => parameter.Choices!, Names),
            LiteralHintParameters = parameters.Where(static parameter => parameter.HasHints)
                .Select(static parameter => parameter.Name).ToHashSet(Names)
        };
    }

    public static bool CouldMatchCommonParameter(string prefix) =>
        Cmdlet.CommonParameters.Concat(CommonParameterAliases)
            .Any(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private static DeclaredParameter? ReadParameter(ParameterAst parameter, Func<TypeName, string?>? describeDeclaredType,
        bool allowLiteralValidateSet, bool allowLiteralHints)
    {
        var name = parameter.Name.VariablePath;
        if (!name.IsUnqualified || !IsLiteralDefault(parameter.DefaultValue))
        {
            return null;
        }

        DeclaredType? type = null;
        var bindings = new Dictionary<string, ParameterBinding>(Names);
        var aliases = new List<string>();
        string[]? choices = null;
        var hasHints = false;
        var hasRange = false;
        foreach (var attribute in parameter.Attributes)
        {
            switch (attribute)
            {
                case TypeConstraintAst constraint when type is null &&
                    DescribeType(constraint.TypeName, describeDeclaredType) is { } described:
                    type = described;
                    break;
                case AttributeAst declaration when IsAttribute(declaration, "Parameter") &&
                    ReadBinding(declaration, out var set, out var binding) && bindings.TryAdd(set, binding):
                    break;
                case AttributeAst declaration when IsAttribute(declaration, "Alias") &&
                    declaration.NamedArguments.Count == 0 && declaration.PositionalArguments.Count > 0 &&
                    declaration.PositionalArguments.All(static arg =>
                        arg is StringConstantExpressionAst literal && IsSimpleAlias(literal.Value)):
                    aliases.AddRange(declaration.PositionalArguments.Cast<StringConstantExpressionAst>().Select(static arg => arg.Value));
                    break;
                case AttributeAst declaration when allowLiteralValidateSet && choices is null &&
                    ReadLiteralAttribute(declaration, "ValidateSet") is { } literalChoices:
                    choices = literalChoices;
                    break;
                case AttributeAst declaration when allowLiteralHints && choices is null &&
                    ReadLiteralAttribute(declaration, "ArgumentCompletions") is { } literalHints:
                    choices = literalHints;
                    hasHints = true;
                    break;
                case AttributeAst declaration when !hasRange && IsLiteralIntegralRange(declaration):
                    hasRange = true;
                    break;
                default:
                    return null;
            }
        }

        if (hasRange && (choices is not null || type?.DisplayName is not (nameof(Int32) or nameof(Int64))))
            return null;

        return choices is not null && type?.IsSwitch == true ? null :
            new(name.UserPath, type ?? new DeclaredType(nameof(Object)), bindings, aliases.ToArray(), choices, hasHints);
    }

    private static bool IsLiteralIntegralRange(AttributeAst attribute) =>
        (IsAttribute(attribute, "ValidateRange") || IsAttribute(attribute, "System.Management.Automation.ValidateRange")) &&
        attribute.NamedArguments.Count == 0 && attribute.PositionalArguments is
        [ConstantExpressionAst { Value: var start }, ConstantExpressionAst { Value: var end }] &&
        (start, end) switch
        {
            (int min, int max) => min <= max,
            (long min, long max) => min <= max,
            _ => false
        };

    private static string[]? ReadLiteralAttribute(AttributeAst attribute, string name)
    {
        // No reflection attribute resolution or constructor calls for an unexecuted helper.
        if (!(IsAttribute(attribute, name) || IsAttribute(attribute, "System.Management.Automation." + name)) ||
            attribute.NamedArguments.Count != 0 || attribute.PositionalArguments.Count is < 1 or > 128 ||
            attribute.PositionalArguments.Any(static argument => argument is not StringConstantExpressionAst literal ||
                literal.Value.Length is < 1 or > 256 || literal.Value.Any(static ch => char.IsControl(ch) ||
                    ch is '\u2018' or '\u2019' or '\u201c' or '\u201d')))
        {
            return null;
        }

        var choices = attribute.PositionalArguments.Cast<StringConstantExpressionAst>().Select(static literal => literal.Value)
            .ToArray();
        return choices.Distinct(Names).Count() == choices.Length ? choices : null;
    }

    internal static bool ShadowsLiteralChoices(ScriptBlockAst script) => script.Find(static node => node is TypeDefinitionAst type &&
        type.Name.ToUpperInvariant() is "VALIDATESET" or "VALIDATESETATTRIBUTE" or "ARGUMENTCOMPLETIONS" or "ARGUMENTCOMPLETIONSATTRIBUTE",
        searchNestedScriptBlocks: true) is not null;

    private static bool ReadBinding(AttributeAst attribute, out string set, out ParameterBinding binding)
    {
        set = AllSets;
        binding = default;
        if (attribute.PositionalArguments.Count != 0 || !UniqueArguments(attribute))
        {
            return false;
        }

        int? position = null;
        var mandatory = false;
        var pipeline = false;
        foreach (var argument in attribute.NamedArguments)
        {
            switch (argument.ArgumentName.ToUpperInvariant())
            {
                case "PARAMETERSETNAME" when ReadString(argument) is { } name && !string.IsNullOrWhiteSpace(name):
                    set = Names.Equals(name, AllSets) ? AllSets : name;
                    break;
                case "POSITION" when !argument.ExpressionOmitted &&
                    argument.Argument is ConstantExpressionAst { Value: int index } && index >= 0:
                    position = index;
                    break;
                case "MANDATORY" when ReadBoolean(argument) is { } required:
                    mandatory = required;
                    break;
                case "VALUEFROMPIPELINE" or "VALUEFROMPIPELINEBYPROPERTYNAME" when ReadBoolean(argument) is { } enabled:
                    pipeline |= enabled;
                    break;
                default:
                    return false;
            }
        }

        binding = new(position, mandatory, pipeline);
        return true;
    }

    private static bool IsAttribute(AttributeAst attribute, string name) =>
        attribute.TypeName is TypeName { AssemblyName: null or "" } type &&
        (Names.Equals(type.Name, name) || Names.Equals(type.Name, name + "Attribute")) &&
        Names.Equals(type.Name, type.Extent.Text);

    private static bool UniqueArguments(AttributeAst attribute) =>
        attribute.NamedArguments.Select(static argument => argument.ArgumentName).Distinct(Names).Count() ==
        attribute.NamedArguments.Count;

    private static string? ReadString(NamedAttributeArgumentAst argument) =>
        !argument.ExpressionOmitted && argument.Argument is StringConstantExpressionAst literal ? literal.Value : null;

    private static bool? ReadBoolean(NamedAttributeArgumentAst argument) => argument.ExpressionOmitted ? true :
        argument.Argument is VariableExpressionAst { VariablePath.IsUnqualified: true } variable
            ? variable.VariablePath.UserPath.ToUpperInvariant() switch { "TRUE" => true, "FALSE" => false, _ => null }
            : null;

    private static bool IsSimpleAlias(string value) => value.Length != 0 && char.IsLetter(value[0]) &&
        value.All(static ch => char.IsLetterOrDigit(ch) || ch is '_' or '-');

    private static DeclaredType? DescribeType(ITypeName typeName, Func<TypeName, string?>? describeDeclaredType) => typeName switch
    {
        TypeName { AssemblyName: null or "" } simple =>
            describeDeclaredType?.Invoke(simple) is { } draftName ? new(draftName) :
            BuiltInTypes.TryGetValue(simple.Name, out var builtIn) ? new(builtIn, Names.Equals(simple.Name, "switch")) : null,
        ArrayTypeName { Rank: 1, AssemblyName: null or "" } array when DescribeType(array.ElementType, describeDeclaredType) is { } element
            => new(element.DisplayName + "[]"),
        _ => null
    };

    private static bool IsLiteralDefault(ExpressionAst? value) => value switch
    {
        null or ConstantExpressionAst => true,
        VariableExpressionAst { VariablePath.IsUnqualified: true } variable =>
            variable.VariablePath.UserPath.Equals("true", StringComparison.OrdinalIgnoreCase) ||
            variable.VariablePath.UserPath.Equals("false", StringComparison.OrdinalIgnoreCase) ||
            variable.VariablePath.UserPath.Equals("null", StringComparison.OrdinalIgnoreCase),
        _ => false
    };

    public sealed record ParameterSet(string Name, bool IsDefault, CommandSignatureParameter[] Parameters);

    private sealed record DeclaredParameter(string Name, DeclaredType Type, Dictionary<string, ParameterBinding> Bindings,
        string[] Aliases, string[]? Choices, bool HasHints);

    private readonly record struct DeclaredType(string DisplayName, bool IsSwitch = false);

    private readonly record struct ParameterBinding(int? Position, bool Mandatory, bool Pipeline);
}
