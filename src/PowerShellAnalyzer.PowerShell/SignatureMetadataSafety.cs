using System.Management.Automation;
using System.Management.Automation.Language;
using System.Reflection;

namespace PowerShellAnalyzer.PowerShell;

internal static class SignatureMetadataSafety
{
    private static readonly Type[] SafeScriptAttributes =
    [
        typeof(AliasAttribute), typeof(AllowEmptyCollectionAttribute), typeof(AllowEmptyStringAttribute),
        typeof(AllowNullAttribute), typeof(ArgumentCompleterAttribute), typeof(ArgumentCompletionsAttribute),
        typeof(CmdletBindingAttribute), typeof(ExperimentalAttribute), typeof(ObsoleteAttribute),
        typeof(OutputTypeAttribute), typeof(ParameterAttribute), typeof(PSDefaultValueAttribute),
        typeof(PSTypeNameAttribute), typeof(SupportsWildcardsAttribute), typeof(ValidateCountAttribute),
        typeof(ValidateLengthAttribute), typeof(ValidateNotNullAttribute), typeof(ValidateNotNullOrEmptyAttribute),
        typeof(ValidateNotNullOrWhiteSpaceAttribute), typeof(ValidatePatternAttribute), typeof(ValidateRangeAttribute),
        typeof(ValidateScriptAttribute), typeof(ValidateSetAttribute)
    ];

    public static bool CanRead(CommandInfo command, out bool acceptsUnmappedArguments)
    {
        acceptsUnmappedArguments = false;
        if (command is CmdletInfo cmdlet)
        {
            var type = cmdlet.ImplementingType;
            acceptsUnmappedArguments = typeof(IDynamicParameters).IsAssignableFrom(type);
            // The SDK materializes attributes during reflection. Inspect their types without
            // constructing them first, including on inherited public parameter members.
            return IsBuiltInCmdlet(cmdlet) || IsSafeCompiledMetadata(type);
        }

        if (command is not FunctionInfo function)
        {
            return false;
        }

        var ast = function.ScriptBlock.Ast;
        var body = ast is FunctionDefinitionAst definition ? definition.Body : ast as ScriptBlockAst;
        if (body is null)
        {
            return false;
        }

        var paramBlock = body.ParamBlock;
        var parameters = (ast as FunctionDefinitionAst)?.Parameters ?? paramBlock?.Parameters;
        if (!body.Attributes.All(IsSafeScriptAttribute) ||
            paramBlock?.Attributes.All(IsSafeScriptAttribute) == false ||
            parameters?.All(parameter => parameter.Attributes.All(attribute => attribute switch
            {
                AttributeAst declaration => IsSafeScriptAttribute(declaration),
                TypeConstraintAst constraint => IsUnqualifiedType(constraint.TypeName),
                _ => false
            })) == false)
        {
            return false;
        }

        acceptsUnmappedArguments = body.DynamicParamBlock is not null || !function.CmdletBinding;
        return true;
    }

    public static bool IsBuiltInCmdlet(CmdletInfo cmdlet)
    {
        var assembly = cmdlet.ImplementingType.Assembly;
        return assembly == typeof(PSCmdlet).Assembly ||
            assembly == typeof(Microsoft.PowerShell.Commands.GetProcessCommand).Assembly ||
            assembly == typeof(Microsoft.PowerShell.Commands.WriteOutputCommand).Assembly;
    }

    private static bool IsSafeCompiledMetadata(Type type) =>
        type.CustomAttributes.All(IsSafeCompiledAttribute) &&
        type.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            .Where(static member => member is FieldInfo or PropertyInfo)
            .Select(static member => member.CustomAttributes.ToArray())
            .Where(static attributes => attributes.Any(attribute => attribute.AttributeType == typeof(ParameterAttribute)))
            .All(static attributes => attributes.All(IsSafeCompiledAttribute));

    private static bool IsSafeCompiledAttribute(CustomAttributeData attribute) =>
        (attribute.AttributeType.Assembly == typeof(object).Assembly ||
         attribute.AttributeType.Assembly == typeof(PSCmdlet).Assembly) &&
        !(attribute.AttributeType == typeof(ValidateSetAttribute) &&
          attribute.ConstructorArguments.Any(static argument => argument.ArgumentType == typeof(Type)));

    private static bool IsSafeScriptAttribute(AttributeAst attribute)
    {
        if (!IsUnqualifiedType(attribute.TypeName) ||
            !attribute.PositionalArguments.All(IsSafeAttributeArgument) ||
            !attribute.NamedArguments.All(argument => argument.ExpressionOmitted || IsSafeAttributeArgument(argument.Argument)))
        {
            return false;
        }

        var name = attribute.TypeName.FullName;
        // Restrict the name before asking the SDK to resolve it, and verify identity in
        // case a script or module has declared its own attribute with the same spelling.
        var knownName = SafeScriptAttributes.Any(type =>
            string.Equals(type.Name, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(type.FullName, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(type.Name[..^"Attribute".Length], name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(type.FullName![..^"Attribute".Length], name, StringComparison.OrdinalIgnoreCase));
        return knownName && Array.IndexOf(SafeScriptAttributes, attribute.TypeName.GetReflectionAttributeType()) >= 0;
    }

    private static bool IsSafeAttributeArgument(ExpressionAst argument) => argument switch
    {
        ConstantExpressionAst => true,
        ScriptBlockExpressionAst => true,
        VariableExpressionAst variable => variable.VariablePath.UserPath.ToLowerInvariant() is "true" or "false" or "null",
        ArrayLiteralAst array => array.Elements.All(IsSafeAttributeArgument),
        _ => false
    };

    internal static bool IsUnqualifiedType(ITypeName name) => string.IsNullOrEmpty(name.AssemblyName) && name switch
    {
        ArrayTypeName array => IsUnqualifiedType(array.ElementType),
        GenericTypeName generic => IsUnqualifiedType(generic.TypeName) && generic.GenericArguments.All(IsUnqualifiedType),
        _ => true
    };
}
