using System.Management.Automation;
using System.Management.Automation.Language;
using Microsoft.PowerShell.Commands;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceOutputCompletion
{
    private const string JsonConverterName = "ConvertFrom-Json";
    private const string QualifiedJsonConverterName = "Microsoft.PowerShell.Utility\\ConvertFrom-Json";

    private static ScriptBlockAst? ParseOutputSource(string source, bool mightBeJson, out Token[] tokens, out ParseError[] errors)
    {
        var script = PowerShellScriptParseService.ParseGuardedEditorSource(source, out tokens, out errors);
        if (script is not null || !mightBeJson || !CanParseWithInertJsonLiteral(source)) return script;
        return CommandSignatureContext.ParseWithIsolatedDynamicKeywords(source, out tokens, out errors);
    }

    internal static bool CanParseWithInertJsonLiteral(string source) =>
        !source.Contains("#requires", StringComparison.OrdinalIgnoreCase) && !CommandSignatureContext.MayDiscoverFromKeyword(source) &&
        EditorCompletionGuard.TryMaskInertText(source, allowLiteralHereStrings: true) is { } code &&
        !CommandSignatureContext.MayProbeAssembly(code);

    private static bool IsJsonConverterName(string? name) =>
        Names.Equals(name, JsonConverterName) || Names.Equals(name, QualifiedJsonConverterName);

    private static CommandAst? LiteralJsonPipelineProducer(PipelineAst pipeline) =>
        pipeline.PipelineElements is [CommandExpressionAst { Redirections.Count: 0,
            Expression: StringConstantExpressionAst literal }, CommandAst converter, ..] &&
        IsQuotedJsonLiteral(literal) && IsJsonConverterName(converter.GetCommandName()) ? converter : null;

    private static bool IsQuotedJsonLiteral(StringConstantExpressionAst literal) =>
        literal.StringConstantType is StringConstantType.SingleQuoted or StringConstantType.SingleQuotedHereString
            or StringConstantType.DoubleQuoted or StringConstantType.DoubleQuotedHereString;

    private static string Unqualified(string name) => name[(name.LastIndexOf('\\') + 1)..];

    private static bool HasSourceFunction(ScriptBlockAst script, string name) =>
        script.Find(node => node is FunctionDefinitionAst function &&
            Names.Equals(CommandSignatureContext.UnqualifiedName(function), Unqualified(name)), true) is not null;

    private static Declaration? ReadLiteralJsonDeclaration(ScriptBlockAst script, Slot slot, CommandElementAst commandName,
        Token[] tokens, ParseError[] errors, Func<string, Func<string, bool>, CommandInfo?> findCommand,
        Func<string, Type, IReadOnlyList<VariablePath>, IDefinitionDiskWitness> watchBinding, CancellationToken token)
    {
        if (commandName is not StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } name ||
            name.Value != name.Extent.Text || !IsJsonConverterName(name.Value) ||
            slot.Producer is not { InvocationOperator: TokenKind.Unknown, Parent: PipelineAst pipeline } ||
            script.UsingStatements.Count != 0 || script.ParamBlock is not null || script.Attributes.Count != 0 ||
            EditorDraftScope.FindInvocationBody(script, slot.Producer, tokens, errors, allowNamedBlocks: false) is not { } body ||
            !ReferenceEquals(body.Scope, script) || body.Block.Traps is { Count: > 0 } ||
            FindProducerStatement(pipeline, body.Block, allowLiteralJsonInput: true) is not { } use)
            return null;

        var argument = ReadJsonArgument(slot.Producer, pipeline);
        if (argument is null ||
            !body.Block.Statements.TakeWhile(statement => !ReferenceEquals(statement, use)).All(statement =>
                WorkspaceModuleExports.IsLiteralInitializer(statement) || statement is FunctionDefinitionAst { IsWorkflow: false }) ||
            HasSourceFunction(script, name.Value) ||
            findCommand(name.Value, candidate => HasSourceFunction(script, candidate)) is not CmdletInfo cmdlet ||
            cmdlet.ImplementingType != typeof(ConvertFromJsonCommand) ||
            SourceRecordOutput.ReadJson(argument.Value.Text, argument.Value.AsHashtable, token) is not { } output)
            return null;

        return new(new Shape.Record(output.Record, output.MaxRecords), "literal ConvertFrom-Json",
            new HashSet<string>(Names), watchBinding(name.Value, cmdlet.ImplementingType, slot.Variables));
    }

    private static (string Text, bool AsHashtable)? ReadJsonArgument(CommandAst converter, PipelineAst pipeline)
    {
        var fromPipeline = ReferenceEquals(LiteralJsonPipelineProducer(pipeline), converter);
        var literal = fromPipeline && pipeline.PipelineElements[0] is CommandExpressionAst { Expression: StringConstantExpressionAst piped }
            ? piped : null;
        var asHashtable = false;
        for (var index = 1; index < converter.CommandElements.Count; index++)
        {
            switch (converter.CommandElements[index])
            {
                case CommandParameterAst { Argument: null } flag when Names.Equals(flag.ParameterName, "AsHashtable") && !asHashtable:
                    asHashtable = true;
                    break;
                case CommandParameterAst input when Names.Equals(input.ParameterName, "InputObject") && literal is null:
                    if ((input.Argument ?? (++index < converter.CommandElements.Count ? converter.CommandElements[index] : null))
                        is not StringConstantExpressionAst named || !IsQuotedJsonLiteral(named))
                        return null;
                    literal = named;
                    break;
                case StringConstantExpressionAst value when literal is null && IsQuotedJsonLiteral(value):
                    literal = value;
                    break;
                default:
                    return null;
            }
        }
        return literal is null ? null : (literal.Value, asHashtable);
    }
}
