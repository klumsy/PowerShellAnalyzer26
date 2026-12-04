using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private static readonly StringComparer ParameterNames = StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> ReservedParameterNames = new(Cmdlet.CommonParameters.Concat(Cmdlet.OptionalCommonParameters)
        .Concat(["vb", "db", "ea", "ev", "wa", "wv", "infa", "iv", "proga", "ov", "ob", "pv", "wi", "cf", "usetx"]), ParameterNames);

    private async Task<WorkspaceRenameAnalysis?> TryAnalyzeParameterRenameAsync(WorkspaceReferenceRequest request, string proposed,
        CancellationToken token)
    {
        if (await ReadParameterAnchorAsync(request, token).ConfigureAwait(false) is not { } anchor) return null;
        var target = anchor.Target;
        var parameter = anchor.Parameter;
        var oldName = parameter.Name.VariablePath.UserPath;
        if (!SourceVariableNavigationResolver.CanRenameParameterVariable(proposed) || ReservedParameterNames.Contains(proposed) ||
            !SourceVariableNavigationResolver.CanRenameParameterVariable(oldName) || ReservedParameterNames.Contains(oldName))
            return Failure("Use a plain PowerShell parameter name, without '$' or '-', that is not automatic or reserved.");
        if (ParameterNames.Equals(oldName, proposed)) return Failure("Choose a different parameter name, not just different capitalization.");
        if (anchor.Spellings.ContainsKey(proposed)) return Failure($"A parameter or alias already uses '{proposed}'.");
        if (request.Root is not { } root || request.Sources.LimitReached || request.Sources.SkippedSources != 0 ||
            target.Source.Path is not { } targetPath || !WorkspaceModuleExports.IsInside(root, targetPath))
            return Failure("Parameter rename requires a complete, file-backed workspace scan.");

        var entries = new List<WorkspaceReference>();
        if (FindParameterBody(parameter) is not { } body) return Failure("Could not verify the parameter's owning scope.");
        Ast scope = body.Parent is FunctionDefinitionAst owner ? owner : body;
        if (ReadParameterBodyEdits(target, parameter, scope, body, oldName, proposed, entries, token) is { } bodyError)
            return Failure(bodyError);

        var survivingNames = anchor.Spellings.Keys.Where(name => !ParameterNames.Equals(name, oldName)).ToArray();
        var before = anchor.Spellings.Keys.Concat(ReservedParameterNames).ToArray();
        var after = survivingNames.Append(proposed).Concat(ReservedParameterNames).ToArray();
        var scanCount = 0;
        foreach (var source in request.Sources.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (Path.GetExtension(source.Path)?.Equals(".psd1", StringComparison.OrdinalIgnoreCase) == true) continue;
            var parsed = ReferenceEquals(source, request.Origin) ? anchor.Origin : ParseReferenceSource(source.Text);
            if (parsed is not { Errors.Length: 0 })
                return Failure($"Resolve parse errors in {source.ShortDisplayPath} before renaming a parameter.");

            foreach (var variable in parsed.Script.FindAll(node => node is VariableExpressionAst, true).Cast<VariableExpressionAst>())
            {
                token.ThrowIfCancellationRequested();
                var path = variable.VariablePath.UserPath;
                if (ParameterNames.Equals(path[(path.IndexOf(':') + 1)..], "PSDefaultParameterValues"))
                    return Failure($"Default parameter values in {source.ShortDisplayPath} may depend on the old binding.");
                if ((!ReferenceEquals(target.Source, source) || variable.Extent.StartOffset < scope.Extent.StartOffset ||
                        variable.Extent.EndOffset > scope.Extent.EndOffset) &&
                    SourceVariableNavigationResolver.MayReadCallerParameter(variable, parsed.Script, oldName, proposed))
                    return Failure($"A variable in {source.ShortDisplayPath} may use the caller's parameter scope.");
            }

            var mayImport = PowerShellScriptParseService.MightImportWorkspaceModule(source.Text);
            var splats = SplatKeyCompletion.ReadSourceParameterSplats(parsed.Script, token).ToLookup(item => item.Command);
            var named = SourceParameterDefinition.ReadUses(parsed.Script, parsed.Errors, token)
                .Where(use => !use.IsSplat).ToLookup(use => use.Command);
            foreach (var call in parsed.Script.FindAll(node => node is CommandAst, true).Cast<CommandAst>())
            {
                token.ThrowIfCancellationRequested();
                var word = call.CommandElements[0];
                var flags = call.CommandElements.OfType<CommandParameterAst>().ToArray();
                var splatCount = call.CommandElements.OfType<VariableExpressionAst>().Count(variable => variable.Splatted);
                if (flags.Length == 0 && splatCount == 0 && call.InvocationOperator != TokenKind.Dot) continue;
                var literal = call.GetCommandName();
                var direct = target.IsScriptEntry ? literal is not null && ScriptLeafMatches(literal, targetPath) :
                    literal is not null && SameName(literal, target.Name);
                var uncertainArgument = flags.Any(flag => BindingChanges(flag.ParameterName)) || splatCount != 0;
                var relativeScript = word is ExpandableStringExpressionAst scriptPath
                    ? DotSourcedDefinitionResolver.GetHelperRelativePath(scriptPath) : null;
                if (literal is null && relativeScript is null && uncertainArgument)
                    return Failure($"A dynamic invocation may pass the parameter in {source.ShortDisplayPath}.");
                if (target.IsScriptEntry && relativeScript is not null) direct = ScriptLeafMatches(relativeScript, targetPath);
                if (direct && call.InvocationOperator == TokenKind.Dot)
                    return Failure($"A dot-invoked call in {source.ShortDisplayPath} may share the caller's variable scope.");
                var possible = direct || (target.IsScriptEntry
                    ? PowerShellScriptParseService.MightNavigateToWorkspaceScript(source.Text, word.Extent.StartOffset)
                    : mayImport && literal is not null);
                if (!possible) continue;
                if (++scanCount > MaxReferenceCandidates)
                    return Failure("Too many possible callers to verify this parameter rename.");

                var resolution = ReferenceEquals(call, anchor.Start?.Command) ? target :
                    await ResolveReferenceCallAsync(source, word, request, token, parameter: true).ConfigureAwait(false);
                if (resolution is null && direct && uncertainArgument)
                    return Failure($"A possible call to this parameter could not be resolved in {source.ShortDisplayPath}.");
                if (!Matches(target, resolution)) continue;
                if (source.Path is not { } path || !WorkspaceModuleExports.IsInside(root, path))
                    return Failure("A verified parameter call is outside the file-backed workspace.");

                var witness = new ParameterReferenceWitness(async ct =>
                    (resolution!.Witness is null || await resolution.Witness.IsCurrentAsync(ct).ConfigureAwait(false)) &&
                    Matches(target, await ResolveReferenceCallAsync(source, word, request, ct, parameter: true).ConfigureAwait(false)));
                var actualSplats = splats[call].ToArray();
                if (actualSplats.Length != splatCount)
                    return Failure($"A parameter splat in {source.ShortDisplayPath} is reused, computed, or not a verified literal table.");

                foreach (var flag in flags.Where(flag => BindingChanges(flag.ParameterName)))
                {
                    if (!ParameterNames.Equals(flag.ParameterName, oldName) ||
                        named[call].FirstOrDefault(use => use.Extent.StartOffset == flag.Extent.StartOffset) is not { } site ||
                        !AddEdit(source, site.Extent, oldName, proposed, "Argument", entries, witness, prefix: 1))
                        return Failure($"An abbreviated or conflicting argument '-{flag.ParameterName}' cannot be renamed safely in {source.ShortDisplayPath}.");
                }
                foreach (var key in actualSplats.SelectMany(splat => splat.Keys).Where(key => BindingChanges(key.Value)))
                {
                    if (!ParameterNames.Equals(key.Value, oldName) ||
                        !AddEdit(source, key.Extent, oldName, proposed, "Splat key", entries, witness, prefix: QuoteWidth(key.Extent.Text)))
                        return Failure($"An abbreviated or conflicting splat key '{key.Value}' cannot be renamed safely in {source.ShortDisplayPath}.");
                }
            }
        }

        foreach (var group in entries.GroupBy(entry => entry.Source))
        {
            if (WorkspaceReplacement.ComposeRename(group.Key, group.ToArray(), oldName, proposed, token) is not { } edit ||
                ParseReferenceSource(edit.Updated) is not { Errors.Length: 0 })
                return Failure($"Could not verify the resulting syntax in {group.Key.ShortDisplayPath}.");
        }
        return new(new WorkspaceReferences(oldName, entries, 0, false, target.Witness) { IsSourceParameter = true },
            $"Rename -{oldName} to -{proposed}. Review the parameter, its variable uses, and verified callers. Existing aliases stay unchanged.");

        bool BindingChanges(string spelling) => ParameterNames.Equals(spelling, oldName) ||
            !MatchesForSpelling(before, spelling).SequenceEqual(MatchesForSpelling(after, spelling), ParameterNames);
    }

    private static ScriptBlockAst? FindParameterBody(ParameterAst parameter) => parameter.Parent switch
    {
        ParamBlockAst { Parent: ScriptBlockAst script } => script,
        FunctionDefinitionAst function => function.Body,
        _ => null
    };

    private static string? ReadParameterBodyEdits(ReferenceTarget target, ParameterAst parameter, Ast scope, ScriptBlockAst body,
        string oldName, string proposed, List<WorkspaceReference> entries, CancellationToken token)
    {
        foreach (var node in scope.FindAll(node => node is VariableExpressionAst or CommandAst or CommandParameterAst or
                     StringConstantExpressionAst or ExpandableStringExpressionAst or MemberExpressionAst or TrapStatementAst or HashtableAst,
                     searchNestedScriptBlocks: true))
        {
            token.ThrowIfCancellationRequested();
            if (SourceVariableNavigationResolver.IsIndirectRenameAccess(node))
                return "An indirect variable access in the parameter's scope prevents a verified rename.";
            if (node is not VariableExpressionAst variable) continue;
            var path = variable.VariablePath;
            if (path.UserPath.StartsWith("variable:", StringComparison.OrdinalIgnoreCase))
                return "A variable-provider reference prevents a verified parameter rename.";
            var separator = path.UserPath.IndexOf(':');
            var name = path.UserPath[(separator + 1)..];
            if (ParameterNames.Equals(name, "PSBoundParameters"))
            {
                if (!path.IsUnqualified && !path.IsLocal)
                    return "A scoped PSBoundParameters access prevents a verified rename.";
                var key = variable.Parent switch
                {
                    IndexExpressionAst index when ReferenceEquals(index.Target, variable) => index.Index as StringConstantExpressionAst,
                    InvokeMemberExpressionAst invoke when ReferenceEquals(invoke.Expression, variable) &&
                        invoke.Member is StringConstantExpressionAst method && ParameterNames.Equals(method.Value, "ContainsKey") &&
                        invoke.Arguments is [StringConstantExpressionAst argument] => argument,
                    _ => null
                };
                if (key is null || ParameterNames.Equals(key.Value, proposed) || !IsDirectUse(variable, scope, body))
                    return "A computed or conflicting PSBoundParameters access prevents a verified rename.";
                if (ParameterNames.Equals(key.Value, oldName) && !AddEdit(target.Source, key.Extent, oldName, proposed,
                    "Bound parameter key", entries, target.Witness, prefix: QuoteWidth(key.Extent.Text)))
                    return "A PSBoundParameters key uses unsupported quoting.";
                continue;
            }
            if (ParameterNames.Equals(name, "MyInvocation") || ParameterNames.Equals(name, "PSCmdlet"))
            {
                var current = (Ast)variable;
                while (current.Parent is MemberExpressionAst member && ReferenceEquals(member.Expression, current))
                {
                    if (member.Member is not StringConstantExpressionAst property || ParameterNames.Equals(property.Value, "BoundParameters"))
                        return "Indirect bound-parameter access prevents a verified rename.";
                    current = member;
                }
            }
            if (!ParameterNames.Equals(name, oldName) && !ParameterNames.Equals(name, proposed)) continue;
            if (path.IsGlobal || path.IsScript && !target.IsScriptEntry) continue;
            var isDeclaration = ReferenceEquals(variable, parameter.Name);
            if (ParameterNames.Equals(name, proposed) || variable.Parent is UsingExpressionAst ||
                !(path.IsUnqualified || path.IsLocal || path.IsPrivate || path.IsScript && target.IsScriptEntry) ||
                !isDeclaration && !IsDirectUse(variable, scope, body))
                return "A conflicting variable, parameter default, or nested scope prevents a verified rename.";
            var text = variable.Extent.Text;
            var braced = text.Length >= 2 && text[1] == '{';
            var prefix = (braced ? 2 : 1) + separator + 1;
            if (text.Length != prefix + oldName.Length + (braced ? 1 : 0) ||
                !AddEdit(target.Source, variable.Extent, oldName, proposed, isDeclaration ? "Parameter" : "Variable use",
                    entries, target.Witness, prefix, isDeclaration))
                return "A variable uses an unsupported spelling. Nothing was edited.";
        }
        return entries.Any(entry => entry.IsDeclaration) ? null : "Could not verify the parameter declaration.";
    }

    private static bool IsDirectUse(Ast node, Ast scope, ScriptBlockAst body)
    {
        for (var ancestor = node.Parent; ancestor is not null && !ReferenceEquals(ancestor, scope); ancestor = ancestor.Parent)
            if (ancestor is ParameterAst or FunctionDefinitionAst || ancestor is ScriptBlockAst block && !ReferenceEquals(block, body))
                return false;
        return true;
    }

    private static bool AddEdit(WorkspaceSource source, IScriptExtent extent, string oldName, string proposed, string role,
        List<WorkspaceReference> entries, IDefinitionDiskWitness? witness, int prefix, bool declaration = false)
    {
        if (prefix + oldName.Length > extent.Text.Length ||
            !extent.Text.AsSpan(prefix, oldName.Length).Equals(oldName, StringComparison.OrdinalIgnoreCase)) return false;
        var row = ReferenceRow(source, extent, declaration, witness, centerPreview: true);
        entries.Add(row with { Offset = row.Offset + prefix, Column = row.Column + prefix, Length = oldName.Length, RenameRole = role,
            RenameSpelling = new(oldName, proposed) });
        return true;
    }

    private static int QuoteWidth(string text) => text.Length > 0 && text[0] is '\'' or '"' ? 1 : 0;
    private static bool ScriptLeafMatches(string literal, string path) =>
        ParameterNames.Equals(literal[(literal.LastIndexOfAny(['/', '\\']) + 1)..], Path.GetFileName(path));

    private static IEnumerable<string> MatchesForSpelling(string[] parameterNames, string spelling) =>
        parameterNames.Contains(spelling, ParameterNames) ? [spelling] :
        parameterNames.Where(name => name.StartsWith(spelling, StringComparison.OrdinalIgnoreCase));
}
