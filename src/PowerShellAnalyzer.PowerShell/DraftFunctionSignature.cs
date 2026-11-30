using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class DraftFunctionSignature
{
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

    public static bool TryRead(FunctionDefinitionAst definition, CancellationToken cancellationToken,
        out CommandSignatureParameter[] parameters)
    {
        parameters = [];
        var body = definition.Body;
        var paramBlock = body.ParamBlock;
        if (body.DynamicParamBlock is not null || body.Attributes.Count > 0 || paramBlock?.Attributes.Count > 0)
        {
            return false;
        }

        var declaration = paramBlock?.Parameters ?? definition.Parameters;
        if (declaration is null)
        {
            return true;
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<CommandSignatureParameter>(declaration.Count);
        var position = 0;
        foreach (var parameter in declaration)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = parameter.Name.VariablePath;
            if (!name.IsUnqualified || !names.Add(name.UserPath) ||
                !IsLiteralDefault(parameter.DefaultValue))
            {
                return false;
            }

            var type = parameter.Attributes switch
            {
                [] => nameof(Object),
                [TypeConstraintAst constraint] => DescribeType(constraint.TypeName),
                _ => null
            };
            if (type is null)
            {
                return false;
            }

            var isSwitch = type == nameof(SwitchParameter);
            result.Add(new CommandSignatureParameter(
                name.UserPath, type, IsMandatory: false, isSwitch ? null : position++, TakesPipelineInput: false));
        }

        parameters = result.ToArray();
        return true;
    }

    private static string? DescribeType(ITypeName typeName) => typeName switch
    {
        TypeName { AssemblyName: null or "" } simple when BuiltInTypes.TryGetValue(simple.Name, out var type) => type,
        ArrayTypeName { Rank: 1, AssemblyName: null or "" } array when DescribeType(array.ElementType) is { } element
            => element + "[]",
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
}
