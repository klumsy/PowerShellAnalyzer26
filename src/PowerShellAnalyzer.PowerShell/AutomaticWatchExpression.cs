using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class AutomaticWatchExpression
{
    internal delegate bool ReadVariable(VariablePath path, out object? value);

    private static readonly DebuggerWatchResult ManualOnly = new([], [], RequiresExplicitEvaluation: true);

    public static DebuggerWatchResult Read(string text, ReadVariable readVariable)
    {
        var script = Parser.ParseInput(text, out _, out var errors);
        if (errors.Length != 0 || script.EndBlock is not { Unnamed: true, Statements: [var statement] } ||
            script.EndBlock.Traps is { Count: > 0 } ||
            script.BeginBlock is not null || script.ProcessBlock is not null || script.CleanBlock is not null ||
            script.DynamicParamBlock is not null || script.ParamBlock is not null ||
            script.UsingStatements.Count != 0 || script.ScriptRequirements is not null ||
            GetSingleExpression(statement) is not { } expression)
        {
            return ManualOnly;
        }

        var members = new Stack<string>();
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
                    members.Push(name.Value);
                    current = member.Expression;
                    continue;
                case ParenExpressionAst paren when GetSingleExpression(paren.Pipeline) is { } inner:
                    current = inner;
                    continue;
                default:
                    return ManualOnly;
            }
            break;
        }

        while (members.TryPop(out var name))
        {
            if (!TryReadMember(value, name, out value))
            {
                return ManualOnly;
            }
        }

        var preview = DebuggerLocalPreview.Capture(string.Empty, value);
        var display = preview.IsTypeOnly ? $"<{preview.TypeName}>" : preview.DisplayValue;
        return new DebuggerWatchResult([value], [], display);
    }

    private static bool TryReadMember(object? source, string name, out object? value)
    {
        value = null;
        if (source is PSObject wrapper && wrapper.BaseObject is PSCustomObject)
        {
            // The extended set bypasses adapted members. A PSVariableProperty is not a stored note.
            if (wrapper.Members["psextended"] is PSMemberSet extended &&
                extended.Members[name] is PSNoteProperty note && note.GetType() == typeof(PSNoteProperty))
            {
                value = note.Value;
                return true;
            }
            return false;
        }

        if (source is string text && string.Equals(name, nameof(string.Length), StringComparison.OrdinalIgnoreCase))
        {
            value = text.Length;
            return true;
        }
        return false;
    }

    private static ExpressionAst? GetSingleExpression(StatementAst statement) =>
        statement is PipelineAst { Background: false, PipelineElements: [CommandExpressionAst { Redirections.Count: 0 } command] }
            ? command.Expression
            : null;
}
