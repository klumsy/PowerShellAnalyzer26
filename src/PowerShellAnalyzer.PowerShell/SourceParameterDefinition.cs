using System.Diagnostics.CodeAnalysis;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class SourceParameterDefinition
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal static SourceParameterUse? FindUse(string source, int caret, CancellationToken token)
    {
        if ((uint)caret > (uint)source.Length || source.Length == 0) return null;
        var line = source.AsSpan(0, caret).LastIndexOfAny('\r', '\n') + 1;
        if (!source.AsSpan(line, Math.Min(caret + 1, source.Length) - line).Contains('-') &&
            !source.AsSpan(0, caret).Contains("@{", StringComparison.Ordinal))
            return null;

        token.ThrowIfCancellationRequested();
        if (PowerShellScriptParseService.ParseGuardedEditorSource(PowerShellScriptParseService.MaskWorkspaceModulePreamble(source),
                out _, out var errors) is not { } script)
            return null;

        return ReadUses(script, errors, token, caret: caret).FirstOrDefault()?.Use;
    }

    internal static SourceParameterDeclaration? FindDeclaration(string source, SourceParameterUse use, int commandOffset,
        bool scriptEntry, CancellationToken token) =>
        ReadParameters(source, commandOffset, scriptEntry, token) is { } spellings && spellings.TryGetValue(use.Spelling, out var parameter)
            // The jump starts at the actual variable token, including its dollar sign or braces.
            ? new("-" + parameter.Name.VariablePath.UserPath, parameter.Name.Extent.StartOffset) : null;

    internal static IReadOnlyDictionary<string, ParameterAst>? ReadParameters(string source, int commandOffset,
        bool scriptEntry, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (PowerShellScriptParseService.ParseGuardedEditorSource(PowerShellScriptParseService.MaskWorkspaceModulePreamble(source),
                out var tokens, out var errors) is not { } script || errors.Length != 0)
            return null;

        IEnumerable<ParameterAst>? parameters;
        if (scriptEntry)
        {
            if (script.DynamicParamBlock is not null || script.ParamBlock is not { } root) return null;
            parameters = root.Parameters;
        }
        else
        {
            if (script.FindAll(static node => node is FunctionDefinitionAst { IsWorkflow: false, Parent: not FunctionMemberAst }, true)
                .Cast<FunctionDefinitionAst>().FirstOrDefault(function =>
                    CommandSignatureContext.GetFunctionNameToken(function, tokens)?.Extent.StartOffset == commandOffset) is not { } function ||
                function.Body.DynamicParamBlock is not null)
                return null;
            parameters = function.Body.ParamBlock?.Parameters ?? function.Parameters;
        }
        if (parameters is null) return null;

        var spellings = new Dictionary<string, ParameterAst>(Names);
        foreach (var parameter in parameters)
        {
            token.ThrowIfCancellationRequested();
            var name = parameter.Name.VariablePath;
            if (!name.IsUnqualified || !spellings.TryAdd(name.UserPath, parameter)) return null;
            foreach (var alias in parameter.Attributes.OfType<AttributeAst>().Where(IsAlias))
            {
                if (alias.NamedArguments.Count != 0 || alias.PositionalArguments.Count == 0) return null;
                foreach (var argument in alias.PositionalArguments)
                    if (argument is not StringConstantExpressionAst literal ||
                        !CommandSignatureContext.IsBareName(literal.Value) || !spellings.TryAdd(literal.Value, parameter))
                        return null;
            }
        }

        return spellings;
    }

    internal static DeclarationSite? ReadDeclarationAt(ScriptBlockAst script, Token[] tokens, int caret)
    {
        if (script.Find(node => node is ParameterAst parameter && parameter.Name.Extent.StartOffset <= caret &&
                caret <= parameter.Name.Extent.EndOffset, searchNestedScriptBlocks: true) is not
            ParameterAst { Name.VariablePath.IsUnqualified: true } match)
            return null;

        if (match.Parent is ParamBlockAst { Parent: ScriptBlockAst root } && ReferenceEquals(root, script))
            return new(match.Name.VariablePath.UserPath, "", root.ParamBlock!.Extent.StartOffset, match.Name.Extent.StartOffset, true);

        var owner = match.Parent is ParamBlockAst { Parent: ScriptBlockAst body } ? body.Parent : match.Parent;
        return owner is FunctionDefinitionAst { IsWorkflow: false, Parent: not FunctionMemberAst } function &&
            CommandSignatureContext.GetFunctionNameToken(function, tokens) is { } word &&
            CommandSignatureContext.IsBareName(word.Text)
            ? new(match.Name.VariablePath.UserPath, word.Text, word.Extent.StartOffset, match.Name.Extent.StartOffset, false) : null;
    }

    internal sealed record DeclarationSite(string Spelling, string CommandName, int BindingOffset, int ParameterOffset, bool IsScriptEntry);

    internal static IEnumerable<UseSite> ReadUses(ScriptBlockAst script, ParseError[] errors, CancellationToken token,
        IReadOnlySet<string>? spellings = null, int? caret = null)
    {
        foreach (var flag in script.FindAll(static node => node is CommandParameterAst { Parent: CommandAst }, true).Cast<CommandParameterAst>())
        {
            token.ThrowIfCancellationRequested();
            var length = flag.ParameterName.Length + 1;
            if (Includes(flag.Extent.StartOffset, length, flag.ParameterName) && TryReadFlag(flag, errors, out var command))
                yield return new(flag.ParameterName, command, flag.Extent, length, false);
        }

        if (errors.Length != 0) yield break;
        foreach (var (key, command) in SplatKeyCompletion.ReadSourceParameterKeys(script,
            key => Includes(key.Extent.StartOffset, key.Extent.EndOffset - key.Extent.StartOffset, key.Value), token))
            yield return new(key.Value, command, key.Extent, key.Extent.EndOffset - key.Extent.StartOffset, true);

        bool Includes(int offset, int length, string spelling) => (caret is null || caret >= offset && caret <= offset + length) &&
            (spellings is null || spellings.Contains(spelling));
    }

    private static bool TryReadFlag(CommandParameterAst flag, ParseError[] errors, [NotNullWhen(true)] out CommandAst? command)
    {
        command = flag.Parent as CommandAst;
        return command is { InvocationOperator: TokenKind.Unknown or TokenKind.Ampersand } &&
            IsStaticName(command.CommandElements[0]) && CommandSignatureContext.IsBareName(flag.ParameterName) &&
            flag.Extent.Text.AsSpan().StartsWith("-" + flag.ParameterName, StringComparison.Ordinal) &&
            !errors.Any(error => error.Extent.StartOffset < flag.Extent.StartOffset + flag.ParameterName.Length + 1 &&
                error.Extent.EndOffset >= flag.Extent.StartOffset) &&
            !command.CommandElements.TakeWhile(element => !ReferenceEquals(element, flag)).Any(
                element => element is StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord, Value: "--" or "--%" });
    }

    internal sealed record UseSite(string Spelling, CommandAst Command, IScriptExtent Extent, int Length, bool IsSplat)
    {
        public SourceParameterUse Use => new(Spelling, Command.CommandElements[0].Extent.StartOffset);
    }

    private static bool IsStaticName(CommandElementAst element) => element switch
    {
        StringConstantExpressionAst literal => CommandSignatureContext.IsCommandName(literal.Value) ||
            literal.Value.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) && WorkspaceScriptInvocation.IsOrdinaryPathLiteral(literal),
        ExpandableStringExpressionAst path => DotSourcedDefinitionResolver.GetHelperRelativePath(path) is not null,
        _ => false
    };

    private static bool IsAlias(AttributeAst attribute) => attribute.TypeName.FullName is { } name &&
        (Names.Equals(name, "Alias") || Names.Equals(name, "AliasAttribute") ||
         Names.Equals(name, "System.Management.Automation.Alias") || Names.Equals(name, "System.Management.Automation.AliasAttribute"));
}
