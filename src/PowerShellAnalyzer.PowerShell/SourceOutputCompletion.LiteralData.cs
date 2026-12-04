using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceOutputCompletion
{
    internal static ScriptBlockAst? ParseOutputSource(string source, bool mightBeLiteralData, out Token[] tokens, out ParseError[] errors)
    {
        var script = PowerShellScriptParseService.ParseGuardedEditorSource(source, out tokens, out errors);
        if (script is not null || !mightBeLiteralData || !CanParseWithInertRecordLiteral(source)) return script;
        return CommandSignatureContext.ParseWithIsolatedDynamicKeywords(source, out tokens, out errors);
    }

    internal static bool CanParseWithInertRecordLiteral(string source) =>
        !source.Contains("#requires", StringComparison.OrdinalIgnoreCase) && !CommandSignatureContext.MayDiscoverFromKeyword(source) &&
        EditorCompletionGuard.TryMaskInertText(source, allowLiteralHereStrings: true, allowRecordSlotLiterals: true) is { } code &&
        !CommandSignatureContext.MayProbeAssembly(code);

    private static CommandAst? LiteralDataPipelineProducer(PipelineAst pipeline) =>
        pipeline.PipelineElements is [CommandExpressionAst { Redirections.Count: 0,
            Expression: StringConstantExpressionAst literal }, CommandAst converter, ..] &&
        IsQuotedDataLiteral(literal) && (IsJsonConverterName(converter.GetCommandName()) ||
            IsCsvCommandName(converter.GetCommandName(), CsvConverterName) || IsStringDataConverterName(converter.GetCommandName())) ? converter : null;

    private static (ExpressionAst Literal, CommandAst FirstStage)? LiteralRecordPipelineInput(PipelineAst pipeline) =>
        pipeline.PipelineElements is [CommandExpressionAst { Redirections.Count: 0,
            Expression: ConvertExpressionAst or ArrayExpressionAst or ArrayLiteralAst } expression, CommandAst first, ..]
            ? (expression.Expression, first)
            : null;

    private static Declaration? ReadLiteralRecordDeclaration(ScriptBlockAst script, Slot slot, CommandElementAst commandName,
        Token[] tokens, ParseError[] errors, Func<string, Func<string, bool>, CommandInfo?> findCommand,
        StockProducerWitness watchBinding, CancellationToken token)
    {
        if (slot.Producer is not { Parent: PipelineAst pipe } producer || LiteralRecordPipelineInput(pipe) is not { } source ||
            !ReferenceEquals(producer, source.FirstStage) ||
            commandName is not StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } name ||
            name.Value != name.Extent.Text ||
            findCommand(name.Value, candidate => HasSourceFunction(script, candidate)) is not CmdletInfo first ||
            VerifiedStockPipeline(script, slot, name.Value, tokens, errors, findCommand, first.ImplementingType,
                allowStoredRecords: true, token: token) is null ||
            !SourceRecordOutput.UsesBuiltinRecordCasts(script) ||
            SourceRecordOutput.ReadLiteralInput(source.Literal, token,
                allowEmptyRecords: first.ImplementingType == typeof(Microsoft.PowerShell.Commands.AddMemberCommand) ||
                    first.ImplementingType == typeof(Microsoft.PowerShell.Commands.SelectObjectCommand)) is not { } output)
            return null;
        return new(new Shape.Record(output.Record, output.MaxRecords) { ExactRows = output.ExactRows },
            "literal PowerShell records", new HashSet<string>(Names),
            watchBinding([new(name.Value, first.ImplementingType)], slot.Variables, null));
    }

    private static bool IsQuotedDataLiteral(StringConstantExpressionAst literal) =>
        literal.StringConstantType is StringConstantType.SingleQuoted or StringConstantType.SingleQuotedHereString
            or StringConstantType.DoubleQuoted or StringConstantType.DoubleQuotedHereString;

    private static string Unqualified(string name) => name[(name.LastIndexOf('\\') + 1)..];

    private static bool HasSourceFunction(ScriptBlockAst script, string name) =>
        script.Find(node => node is FunctionDefinitionAst function &&
            Names.Equals(CommandSignatureContext.UnqualifiedName(function), Unqualified(name)), true) is not null;

    private static PipelineAst? VerifiedStockPipeline(ScriptBlockAst script, Slot slot, string name,
        Token[] tokens, ParseError[] errors, Func<string, Func<string, bool>, CommandInfo?> findCommand, Type expected,
        AssignmentStatementAst? pathInitializer = null, bool allowStoredRecords = false, CancellationToken token = default)
    {
        if (slot.Producer is not { InvocationOperator: TokenKind.Unknown, Parent: PipelineAst pipeline } producer ||
            script.UsingStatements.Count != 0 || script.ParamBlock is not null || script.Attributes.Count != 0 ||
            EditorDraftScope.FindInvocationBody(script, producer, tokens, errors, allowNamedBlocks: false) is not { } body ||
            !ReferenceEquals(body.Scope, script) || body.Block.Traps is { Count: > 0 } ||
            FindProducerStatement(pipeline, body.Block, allowLiteralDataInput: true) is not { } use ||
            !body.Block.Statements.TakeWhile(statement => !ReferenceEquals(statement, use)).All(statement =>
                ReferenceEquals(statement, pathInitializer) || IsInertDataInitializer(statement) ||
                allowStoredRecords && IsStoredRecordInitializer(statement, token)) ||
            findCommand(name, candidate => HasSourceFunction(script, candidate)) is not CmdletInfo { ImplementingType: var actual } ||
            actual != expected)
            return null;
        return pipeline;
    }

    private static bool IsInertDataInitializer(StatementAst statement) =>
        WorkspaceModuleExports.IsLiteralInitializer(statement) || statement is FunctionDefinitionAst { IsWorkflow: false };
}
