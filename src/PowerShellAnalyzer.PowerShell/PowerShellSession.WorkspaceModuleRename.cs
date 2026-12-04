using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private async Task<WorkspaceRenameAnalysis> AnalyzeModuleRenameAsync(WorkspaceReferenceRequest request,
        WorkspaceReferences references, string proposed, CancellationToken token)
    {
        var declaration = references.Entries[0];
        var previous = references.Name;
        if (!references.IsModuleExport || declaration.Source.Path is not { } declarationPath || request.Root is not { } root)
            return Failure("Rename requires a verified workspace import of this module export.");
        if (references.ModuleRenameScope is not { } moduleScope)
            return Failure("Cannot safely rename a generated, shared, or changing module export.");
        if (!moduleScope.Sources.All(snapshot => request.Sources.Entries.Any(source =>
                ReferencePathsEqual(source.Path, snapshot.SourcePath) && source.Text == snapshot.Text)))
            return Failure("The module's source catalog is incomplete or changed. Nothing was renamed.");
        var modulePath = moduleScope.RootScriptPath;
        var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var moduleFiles = moduleScope.Sources.Select(source => source.SourcePath).ToHashSet(pathComparer);
        var listOffsets = new Dictionary<string, HashSet<int>>(pathComparer);
        if (WorkspaceModuleExports.PlanLiteralFunctionListRename(moduleScope, previous, proposed, listOffsets, token) is { } listConflict)
            return Failure(listConflict);
        if (!ReferencePathsEqual(modulePath, declarationPath) &&
            WorkspaceModuleExports.FindOtherRenameConsumer(request, [declarationPath], modulePath, token) is { } other)
            return Failure($"The declaration also belongs to a possible module loader in {other}. Nothing was renamed.");
        if (listOffsets.Count > 0 && WorkspaceModuleExports.FindOtherRenameConsumer(request, listOffsets.Keys,
                modulePath, token, moduleFiles) is { } consumer)
            return Failure($"The module export list is shared with a possible loader in {consumer}. Nothing was renamed.");
        if (await CheckRenameAvailabilityAsync(proposed, token).ConfigureAwait(false) is { } conflict)
            return Failure(conflict);

        var edits = new List<WorkspaceReference> { declaration };
        var existing = new HashSet<(WorkspaceSource, int)>();
        var proposedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { proposed };
        foreach (var site in references.Entries.Skip(1))
        {
            existing.Add((site.Source, site.Offset));
            if (site.ModuleImport is WorkspaceModuleImportKind.Alias or WorkspaceModuleImportKind.PrefixedAlias)
                continue;
            var text = site.Source.Text.AsSpan(site.Offset, site.Length);
            var qualifierLength = text.LastIndexOf('\\') + 1;
            var spelling = text[qualifierLength..].ToString();
            var replacement = proposed;
            if (site.ModuleImport == WorkspaceModuleImportKind.Prefixed)
            {
                if (!TryGetRenamePrefix(spelling, previous, out var prefix))
                    return Failure("Could not verify the import prefix for this call.");
                replacement = WorkspaceModuleExports.PrefixName(proposed, prefix);
                proposedNames.Add(replacement);
            }
            edits.Add(site with { Offset = site.Offset + qualifierLength, Column = site.Column + qualifierLength,
                Length = spelling.Length, RenameSpelling = new(spelling, replacement) });
        }

        foreach (var source in request.Sources.Entries)
        {
            token.ThrowIfCancellationRequested();
            var literals = new List<StringConstantExpressionAst>();
            var inModuleScope = source.Path is { } moduleFile && moduleFiles.Contains(moduleFile);
            var computed = source.Path is { } literalPath && listOffsets.TryGetValue(literalPath, out var offsets) ? offsets : [];
            if (source.Path is { } path && !WorkspaceModuleExports.ReadLiteralRenameMetadata(root, modulePath, path,
                    source.Text, inModuleScope, previous, proposed, computed, literals))
                return Failure($"Cannot safely rename a generated, indirect, or changing module export in {source.DisplayPath}.");

            var metadataOffsets = literals.Select(literal => literal.Extent.StartOffset).ToHashSet();
            foreach (var literal in literals)
            {
                var quote = literal.StringConstantType == StringConstantType.BareWord ? 0 : 1;
                var start = literal.Extent.StartOffset + quote;
                if (literal.Extent.EndOffset - literal.Extent.StartOffset != previous.Length + 2 * quote ||
                    !source.Text.AsSpan(start, previous.Length).Equals(previous, StringComparison.OrdinalIgnoreCase))
                    return Indirect(source);
                var entry = ReferenceRow(source, literal.Extent, false, null, previous.Length);
                var role = literal.Parent is CommandAst alias && alias.GetCommandName() is { } command &&
                    (SameName(command, "Set-Alias") || SameName(command, "New-Alias")) ? "Alias target"
                    : computed.Contains(literal.Extent.StartOffset) ? "Module export list"
                    : inModuleScope ? "Module export" : "Manifest export";
                edits.Add(entry with { Offset = start, Column = entry.Column + quote, RenameRole = role });
            }

            if (ParseReferenceSource(source.Text) is not { Errors.Length: 0 } parsed)
                return Failure($"Could not check possible module references in {source.DisplayPath}.");
            var mayDynamicallyUseModule = inModuleScope ||
                references.Entries.Any(site => ReferenceEquals(site.Source, source)) ||
                source.Text.Contains(previous, StringComparison.OrdinalIgnoreCase);
            foreach (var node in parsed.Script.FindAll(node => node is CommandAst or FunctionDefinitionAst or VariableExpressionAst, true))
            {
                token.ThrowIfCancellationRequested();
                if (node is FunctionDefinitionAst { Parent: not FunctionMemberAst } function &&
                    IsProposed(CommandSignatureContext.UnqualifiedName(function)))
                    return Failure($"A declaration already uses the proposed name in {source.DisplayPath}.");
                if (node is VariableExpressionAst variable && (IsNamePath(variable.VariablePath.UserPath, previous, proposed) ||
                    variable.VariablePath.UserPath.StartsWith("function:", StringComparison.OrdinalIgnoreCase) &&
                    IsProposed(variable.VariablePath.UserPath["function:".Length..]))) return Indirect(source);

                if (node is not CommandAst { CommandElements.Count: > 0 } call) continue;
                if (call.CommandElements[0] is StringConstantExpressionAst word)
                {
                    if (IsProposed(word.Value)) return Failure($"A call already uses the proposed name in {source.DisplayPath}.");
                    if (CouldCallOld(word.Value) && !existing.Contains((source, word.Extent.StartOffset)))
                        return Indirect(source);
                }
                else if (mayDynamicallyUseModule && call.InvocationOperator == TokenKind.Ampersand)
                    return Indirect(source);
                var invoked = call.GetCommandName();
                var takesPatterns = invoked is not null && (SameName(invoked, "Get-Command") ||
                    SameName(invoked, "Import-Module") || SameName(invoked, "ipmo"));
                var examinesCommands = takesPatterns || invoked is not null && CommandNameOperations.Any(name => SameName(invoked, name));
                if (call.Find(ast => ast is StringConstantExpressionAst literal && !metadataOffsets.Contains(literal.Extent.StartOffset) &&
                    (IsNamePath(literal.Value, previous, proposed) || examinesCommands &&
                    (CouldCallOld(literal.Value) || IsProposed(literal.Value) || takesPatterns && CouldMatchPattern(literal.Value))), false) is not null)
                    return Indirect(source);
            }
        }

        // Rebind every original call, including unchanged aliases, over the exact proposed drafts.
        var changes = new Dictionary<WorkspaceSource, WorkspaceReplacement.Change>(ReferenceEqualityComparer.Instance);
        foreach (var group in edits.GroupBy(edit => edit.Source, (IEqualityComparer<WorkspaceSource>)ReferenceEqualityComparer.Instance))
        {
            var source = group.Key;
            if (WorkspaceReplacement.ComposeRename(source, group.ToArray(), previous, proposed, token) is not { } change)
                return Failure($"Could not compose verified edits in {source.DisplayPath}.");
            changes.Add(source, change);
        }
        var projected = request.Sources.Entries.ToDictionary(source => source,
            source => changes.TryGetValue(source, out var change) ? source with { Text = change.Updated } : source);
        var scripts = request.OpenScripts.Where(script => !changes.Keys.Any(source => ReferencePathsEqual(source.Path, script.SourcePath)))
            .Concat(changes.Select(change => new WorkspaceScriptSnapshot(change.Key.Path!, change.Value.Updated, 0))).ToArray();
        var recheck = request with { Origin = projected[declaration.Source], Caret = Translate(declaration), OpenScripts = scripts,
            Sources = request.Sources with { Entries = request.Sources.Entries.Select(source => projected[source]).ToArray() } };
        if (await FindWorkspaceReferencesAsync(recheck, token).ConfigureAwait(false) is not
                { IsModuleExport: true, ModuleRenameScope: { } updatedScope, SkippedSources: 0, LimitReached: false, UnresolvedCalls: 0 } verified ||
            !ReferencePathsEqual(modulePath, updatedScope.RootScriptPath) ||
            moduleFiles.Count != updatedScope.Sources.Count || !moduleFiles.SetEquals(updatedScope.Sources.Select(source => source.SourcePath)) ||
            !updatedScope.Sources.All(snapshot => recheck.Sources.Entries.Any(source =>
                ReferencePathsEqual(source.Path, snapshot.SourcePath) && source.Text == snapshot.Text)) ||
            !verified.Entries.Select(site => (site.Source, site.Offset, site.ModuleImport)).ToHashSet().SetEquals(
                references.Entries.Select(site => (projected[site.Source], Translate(site), site.ModuleImport))))
            return Failure("The proposed name would change a verified import or alias binding. Nothing was renamed.");

        // Unchanged alias call sites still carry source and import witnesses for Apply.
        return new(references with { Entries = edits.ToArray(), AnchorWitness = new ModuleRenameWitness(
                references.Entries.Select(site => site.Witness).Prepend(references.AnchorWitness).OfType<IDefinitionDiskWitness>()
                    .Distinct<IDefinitionDiskWitness>(ReferenceEqualityComparer.Instance).ToArray()) },
            $"Rename {previous} to {proposed}. Review the declaration, exports, alias targets, and callers. Alias names stay unchanged.");

        bool IsProposed(string word) => proposedNames.Contains(word[(word.LastIndexOf('\\') + 1)..]);
        bool CouldCallOld(string word) => SameName(word, previous) || TryGetRenamePrefix(word[(word.LastIndexOf('\\') + 1)..], previous, out _);
        bool CouldMatchPattern(string value)
        {
            if (!WildcardPattern.ContainsWildcardCharacters(value)) return false;
            try
            {
                var pattern = WildcardPattern.Get(value[(value.LastIndexOf('\\') + 1)..], WildcardOptions.IgnoreCase | WildcardOptions.CultureInvariant);
                return pattern.IsMatch(previous) || proposedNames.Any(pattern.IsMatch);
            }
            catch (WildcardPatternException) { return true; }
        }
        int Translate(WorkspaceReference entry) => entry.Offset + (changes.TryGetValue(entry.Source, out var change)
            ? change.Edits.Where(edit => edit.Offset < entry.Offset).Sum(edit => edit.After.Length - edit.Before.Length) : 0);
    }

    private static bool TryGetRenamePrefix(string word, string name, out string prefix)
    {
        prefix = "";
        if (word.Length <= name.Length) return false;
        var length = word.Length - name.Length;
        var index = name.IndexOf('-') is > 0 and var hyphen ? hyphen + 1 : 0;
        if (!word.AsSpan(0, index).Equals(name.AsSpan(0, index), StringComparison.OrdinalIgnoreCase) ||
            !word.AsSpan(index + length).Equals(name.AsSpan(index), StringComparison.OrdinalIgnoreCase)) return false;
        prefix = word.Substring(index, length);
        return WorkspaceModuleExports.IsLiteralPrefix(prefix);
    }

    private sealed record ModuleRenameWitness(IReadOnlyList<IDefinitionDiskWitness> Witnesses) : IDefinitionDiskWitness
    {
        public async Task<bool> IsCurrentAsync(CancellationToken token)
        {
            foreach (var witness in Witnesses)
                if (!await witness.IsCurrentAsync(token).ConfigureAwait(false)) return false;
            return true;
        }
    }
}
