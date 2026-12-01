using System.Management.Automation;
using System.Management.Automation.Language;
using System.Text.RegularExpressions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class AutomaticWatchExpression
{
    internal delegate bool ReadVariable(VariablePath path, out object? value);

    private static readonly DebuggerWatchResult ManualOnly = new([], [], RequiresExplicitEvaluation: true);

    public static ExpressionAst? Parse(string text)
    {
        // PowerShell's full parser can resolve modules and dynamic keywords before it returns an AST.
        if (MayDiscoverFromText(text))
        {
            return null;
        }

        var script = Parser.ParseInput(text, out _, out var errors);
        if (errors.Length != 0 || script.EndBlock is not { Unnamed: true, Statements: [var statement] } ||
            script.EndBlock.Traps is { Count: > 0 } ||
            script.BeginBlock is not null || script.ProcessBlock is not null || script.CleanBlock is not null ||
            script.DynamicParamBlock is not null || script.ParamBlock is not null ||
            script.UsingStatements.Count != 0 || script.ScriptRequirements is not null)
        {
            return null;
        }
        return GetSingleExpression(statement);
    }

    internal static bool MayDiscoverFromText(string text) => ParserDirectives().IsMatch(text);

    [GeneratedRegex(@"\b(?:using|configuration)\b|#\s*requires\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ParserDirectives();

    public static DebuggerWatchResult Read(ExpressionAst? expression, ReadVariable readVariable)
    {
        var accessors = new Stack<StoredDebuggerAccess>();
        var current = expression;
        object? value;
        while (true)
        {
            switch (current)
            {
                case ConstantExpressionAst constant:
                    value = constant.Value;
                    break;
                case VariableExpressionAst { Splatted: false, VariablePath.IsVariable: true } variable:
                    if (!readVariable(variable.VariablePath, out value))
                    {
                        return ManualOnly;
                    }
                    break;
                case MemberExpressionAst { Static: false, Member: StringConstantExpressionAst { Value.Length: > 0 } name } member
                    when member.GetType() == typeof(MemberExpressionAst):
                    accessors.Push(StoredDebuggerAccess.ForMember(name.Value));
                    current = member.Expression;
                    continue;
                case IndexExpressionAst { NullConditional: false, Index: ConstantExpressionAst { Value: int index } } subscript:
                    accessors.Push(StoredDebuggerAccess.ForIndex(index));
                    current = subscript.Target;
                    continue;
                case IndexExpressionAst { NullConditional: false, Index: StringConstantExpressionAst key } dictionary
                    when StoredDebuggerAccess.IsQuotedKey(key):
                    accessors.Push(StoredDebuggerAccess.ForKey(key.Value));
                    current = dictionary.Target;
                    continue;
                case ParenExpressionAst paren when GetSingleExpression(paren.Pipeline) is { } inner:
                    current = inner;
                    continue;
                default:
                    return ManualOnly;
            }
            break;
        }

        while (accessors.TryPop(out var accessor))
        {
            if (!accessor.TryRead(value, out value, watchPreview: true))
            {
                return ManualOnly;
            }
        }

        var preview = DebuggerLocalPreview.Capture(string.Empty, value);
        var display = preview.IsTypeOnly ? $"<{preview.TypeName}>" : preview.DisplayValue;
        return new DebuggerWatchResult([value], [], display);
    }

    private static ExpressionAst? GetSingleExpression(StatementAst statement) =>
        statement is PipelineAst { Background: false, PipelineElements: [CommandExpressionAst { Redirections.Count: 0 } command] }
            ? command.Expression
            : null;
}
