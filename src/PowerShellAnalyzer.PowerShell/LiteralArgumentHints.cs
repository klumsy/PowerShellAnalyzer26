using System.Management.Automation;
using System.Management.Automation.Language;
using System.Management.Automation.Runspaces;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class LiteralArgumentHints
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal static CompletionItem[]? CompleteDraft(string source, int caret, Runspace runspace,
        Func<CompletionItem[]> readNative, Func<string, bool> hasLiveCommand,
        Func<string, IDefinitionDiskWitness?> witness, CancellationToken token)
    {
        if (!source.Contains("ArgumentCompletions", StringComparison.OrdinalIgnoreCase) ||
            ReadSite(source, caret) is not { } site || hasLiveCommand(site.Name) ||
            CommandSignatureContext.FindDraftFunction(site.Script, site.Command, site.Name, site.Tokens, site.Errors) is not { } definition ||
            ReadChoices(runspace, site, definition.Body, definition.Parameters, token) is not { } choices)
            return null;

        var suggestions = DotSourcedLiteralValues.ProjectRows(site.Value, choices.Values,
            $"Suggested value of -{choices.Parameter} in draft function {definition.Name}", []);
        if (suggestions.Length == 0 || witness(site.Name) is not { } guard) return null;

        // Honor registered completers. Replace the SDK rows only if they are file fallbacks or agree with this declaration.
        var native = readNative();
        if (native.Any(row => !HasSpan(site, row) || row.Kind is not (CompletionKind.ProviderItem or CompletionKind.ProviderContainer) &&
                !MatchesLiteral(site, row, choices.Values)))
            return native;
        return suggestions.Select(item => item with { SourceDiskWitness = guard }).ToArray();
    }

    internal static void QuoteLive(string source, int caret, Runspace runspace, CompletionItem[] rows,
        Func<string, FunctionInfo?> findLive, Func<bool> hasNoDefaults,
        Func<string, ScriptBlock, IDefinitionDiskWitness> witness, CancellationToken token)
    {
        if (!rows.Any(row => IsRawValue(row) && DotSourcedLiteralValues.Quote(row.ListItemText, '\0') != row.CompletionText) ||
            ReadSite(source, caret) is not { } site || HasDraft(site.Script, site.Name) || !hasNoDefaults() ||
            findLive(site.Name) is not { } live || HasDraft(site.Script, live.Name) ||
            ReadLiveChoices(runspace, site, live, token) is not { } choices)
            return;

        IDefinitionDiskWitness? guard = null;
        for (var index = 0; index < rows.Length; index++)
        {
            var row = rows[index];
            if (!HasSpan(site, row) || !IsRawValue(row) || !choices.Values.Contains(row.ListItemText, StringComparer.Ordinal)) continue;
            var insertion = DotSourcedLiteralValues.Quote(row.ListItemText, site.Value.Quote);
            if (insertion != row.CompletionText)
                rows[index] = row with { VerifiedParameterValueInsertion = insertion, SourceDiskWitness = guard ??= witness(site.Name, live.ScriptBlock) };
        }
    }

    private static (string Parameter, string[] Values)? ReadLiveChoices(Runspace runspace, Site site, FunctionInfo function, CancellationToken token)
    {
        var ast = function.ScriptBlock.Ast;
        if (ast.Extent.EndOffset - ast.Extent.StartOffset > 131_072) return null;
        return ast switch
        {
            FunctionDefinitionAst definition => ReadChoices(runspace, site, definition.Body, definition.Parameters, token),
            ScriptBlockAst body => ReadChoices(runspace, site, body, inline: null, token),
            _ => null
        };
    }

    private static Site? ReadSite(string source, int caret)
    {
        if (source.Length > 32_768 || caret <= 0 || caret > source.Length ||
            source.Contains("#requires", StringComparison.OrdinalIgnoreCase) ||
            CommandSignatureContext.MayDiscoverFromKeyword(source) ||
            CommandSignatureContext.MayProbeAssembly(source, allowUnqualifiedTypeLists: true) ||
            PowerShellScriptParseService.ParseGuardedEditorSource(source, out var tokens, out var errors) is not { } script ||
            errors.Length > 1 || SignatureTokenStream.IsInComment(tokens, caret) || script.UsingStatements.Count != 0 ||
            DraftFunctionSignature.ShadowsLiteralChoices(script))
            return null;

        var command = script.Find(node => node is CommandAst invocation && invocation.Extent.StartOffset < caret &&
            (caret <= invocation.Extent.EndOffset || source.AsSpan(invocation.Extent.EndOffset,
                caret - invocation.Extent.EndOffset).IndexOfAnyExcept(' ', '\t') < 0), true) as CommandAst;
        if (command is not { InvocationOperator: TokenKind.Unknown, Redirections.Count: 0 } ||
            command.CommandElements[0] is not StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } name ||
            name.Value != name.Extent.Text || !CommandSignatureContext.IsBareName(name.Value) ||
            EditorDraftScope.HasUncertainParameters(command) || DraftMethodReceiver.FindBody(command) is not { } body ||
            !body.Block.Statements.Take(body.Index).All(statement => statement is FunctionDefinitionAst || WorkspaceModuleExports.IsLiteralInitializer(statement)) ||
            DotSourcedLiteralValues.ReadValueSite(source, caret, script, tokens, command, name, errors) is not { } value)
            return null;
        return new(script, tokens, errors, command, name.Value, value);
    }

    private static (string Parameter, string[] Values)? ReadChoices(Runspace runspace, Site site, ScriptBlockAst body,
        IEnumerable<ParameterAst>? inline, CancellationToken token)
    {
        if (body.UsingStatements.Count != 0 || DraftFunctionSignature.ShadowsLiteralChoices(body) ||
            DraftFunctionSignature.Read(body, inline, token, allowLiteralValidateSet: true, allowLiteralHints: true) is not { } signature ||
            DraftArgumentBinding.FindBoundParameter(site.Command, site.Value.Argument, site.Value.EmptyParameter, signature) is not { } name ||
            !signature.LiteralHintParameters.Contains(name) || !signature.LiteralChoices.TryGetValue(name, out var values))
            return null;

        var parameters = inline ?? body.ParamBlock?.Parameters;
        if (!DotSourcedLiteralValues.IsSupportedArray(site.Value, parameters, name, values, allowOtherLiterals: true)) return null;
        var previous = Runspace.DefaultRunspace;
        try
        {
            Runspace.DefaultRunspace = runspace;
            return (body.ParamBlock?.Attributes ?? []).Concat((parameters ?? []).SelectMany(parameter => parameter.Attributes.OfType<AttributeAst>()))
                .All(IsBuiltInAttribute) ? (name, values) : null;
        }
        catch (Exception ex) when (ex is RuntimeException or TypeLoadException or FileLoadException) { return null; }
        finally { Runspace.DefaultRunspace = previous; }

        static bool IsBuiltInAttribute(AttributeAst attribute)
        {
            var text = attribute.TypeName.Name;
            var expected = text[(text.LastIndexOf('.') + 1)..].ToUpperInvariant() switch
            {
                "ALIAS" or "ALIASATTRIBUTE" => typeof(AliasAttribute),
                "PARAMETER" or "PARAMETERATTRIBUTE" => typeof(ParameterAttribute),
                "CMDLETBINDING" or "CMDLETBINDINGATTRIBUTE" => typeof(CmdletBindingAttribute),
                "VALIDATESET" or "VALIDATESETATTRIBUTE" => typeof(ValidateSetAttribute),
                "ARGUMENTCOMPLETIONS" or "ARGUMENTCOMPLETIONSATTRIBUTE" => typeof(ArgumentCompletionsAttribute),
                _ => null
            };
            return expected is not null && attribute.TypeName.GetReflectionAttributeType() == expected;
        }
    }

    private static bool HasDraft(ScriptBlockAst script, string name) => script.Find(node => node is FunctionDefinitionAst function &&
        Names.Equals(CommandSignatureContext.UnqualifiedName(function), name), true) is not null;

    private static bool IsRawValue(CompletionItem row) => row.Kind == CompletionKind.ParameterValue &&
        row.ListItemText.Length != 0 && row.CompletionText == row.ListItemText && row.ToolTip == row.ListItemText;

    private static bool MatchesLiteral(Site site, CompletionItem row, string[] values) => row.Kind == CompletionKind.ParameterValue &&
        values.Contains(row.ListItemText, StringComparer.Ordinal) && (IsRawValue(row) ||
            row.CompletionText == DotSourcedLiteralValues.Quote(row.ListItemText, site.Value.Quote));

    private static bool HasSpan(Site site, CompletionItem row) =>
        row.ReplacementIndex == site.Value.Start && row.ReplacementLength == site.Value.Length;

    private sealed record Site(ScriptBlockAst Script, Token[] Tokens, ParseError[] Errors, CommandAst Command,
        string Name, DotSourcedLiteralValues.ValueSite Value);
}
