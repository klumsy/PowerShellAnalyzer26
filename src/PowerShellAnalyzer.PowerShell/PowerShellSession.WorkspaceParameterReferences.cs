using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public Task<WorkspaceReferences?> FindWorkspaceParameterReferencesAsync(WorkspaceReferenceRequest request,
        CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        var token = cancellationToken;
        if (await ReadParameterAnchorAsync(request, token).ConfigureAwait(false) is not
            { Origin: var origin, Start: var start, Target: var anchor, Parameter: var parameter, Spellings: var parameters })
            return null;

        var acceptedNames = parameters.Where(pair => ReferenceEquals(pair.Value, parameter))
            .Select(pair => pair.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var anchorWitness = start is null ? null : Witness(request.Origin, start.Command.CommandElements[0], anchor);
        var entries = new List<WorkspaceReference>
        {
            ReferenceRow(anchor.Source, parameter.Name.Extent, true, anchorWitness, centerPreview: true)
        };
        var skipped = request.Sources.SkippedSources;
        var limited = request.Sources.LimitReached;
        var candidates = 0;
        foreach (var source in request.Sources.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!acceptedNames.Any(name => source.Text.Contains(name, StringComparison.OrdinalIgnoreCase))) continue;
            var parsed = ReferenceEquals(source, request.Origin) ? origin : ParseReferenceSource(source.Text);
            if (parsed is not { Errors.Length: 0 })
            {
                skipped++;
                continue;
            }

            var bindings = new Dictionary<CommandAst, IDefinitionDiskWitness?>(ReferenceEqualityComparer.Instance);
            var mayImport = !anchor.IsScriptEntry && PowerShellScriptParseService.MightImportWorkspaceModule(source.Text);
            foreach (var use in SourceParameterDefinition.ReadUses(parsed.Script, parsed.Errors, token, acceptedNames))
            {
                var word = use.Command.CommandElements[0];
                if (!MayMatchCommand(source, word, mayImport)) continue;
                if (++candidates > MaxReferenceCandidates)
                {
                    limited = true;
                    break;
                }
                if (!bindings.TryGetValue(use.Command, out var witness))
                {
                    var binding = ReferenceEquals(start?.Command, use.Command) ? anchor :
                        await ResolveAsync(source, word, token).ConfigureAwait(false);
                    witness = Matches(anchor, binding) ? Witness(source, word, binding!) : null;
                    bindings.Add(use.Command, witness);
                }
                if (witness is not null)
                    entries.Add(ReferenceRow(source, use.Extent, false, witness, use.Length, centerPreview: true) with
                    { ParameterAccess = use.IsSplat ? "Splat key" : "Argument" });
            }
            if (candidates > MaxReferenceCandidates) break;
        }

        if (anchorWitness is not null && !await anchorWitness.IsCurrentAsync(token).ConfigureAwait(false)) return null;
        return new WorkspaceReferences("-" + parameter.Name.VariablePath.UserPath, entries, skipped, limited, anchorWitness)
        { IsSourceParameter = true };

        bool MayMatchCommand(WorkspaceSource source, CommandElementAst word, bool mayImport)
        {
            if (anchor.IsScriptEntry)
                return PowerShellScriptParseService.MightNavigateToWorkspaceScript(source.Text, word.Extent.StartOffset);
            return word is StringConstantExpressionAst literal &&
                (mayImport || literal.Value.AsSpan(literal.Value.LastIndexOf('\\') + 1).Equals(anchor.Name, StringComparison.OrdinalIgnoreCase));
        }

        Task<ReferenceTarget?> ResolveAsync(WorkspaceSource source, CommandElementAst word, CancellationToken ct) =>
            ResolveReferenceCallAsync(source, word, request, ct, parameter: true);

        IDefinitionDiskWitness Witness(WorkspaceSource source, CommandElementAst word, ReferenceTarget proof) =>
            new ParameterReferenceWitness(async ct => (proof.Witness is null || await proof.Witness.IsCurrentAsync(ct).ConfigureAwait(false)) &&
                Matches(proof, await ResolveAsync(source, word, ct).ConfigureAwait(false)));
    }, cancellationToken);

    private async Task<ParameterAnchor?> ReadParameterAnchorAsync(WorkspaceReferenceRequest request, CancellationToken token)
    {
        if (ParseReferenceSource(request.Origin.Text) is not { Errors.Length: 0 } origin) return null;
        var start = SourceParameterDefinition.ReadUses(origin.Script, origin.Errors, token, caret: request.Caret).FirstOrDefault();
        var declaration = start is null ? SourceParameterDefinition.ReadDeclarationAt(origin.Script, origin.Tokens, request.Caret) : null;
        ReferenceTarget? target = null;
        if (start is not null)
            target = await ResolveReferenceCallAsync(request.Origin, start.Command.CommandElements[0], request, token, parameter: true)
                .ConfigureAwait(false);
        else if (declaration is not null && (!declaration.IsScriptEntry || Path.GetExtension(request.Origin.Path)
            ?.Equals(".ps1", StringComparison.OrdinalIgnoreCase) == true))
            target = new(request.Origin, declaration.CommandName, declaration.BindingOffset, null, declaration.IsScriptEntry);

        var spelling = start?.Spelling ?? declaration?.Spelling;
        if (target is null || spelling is null ||
            SourceParameterDefinition.ReadParameters(target.Source.Text, target.Offset, target.IsScriptEntry, token) is not { } spellings ||
            !spellings.TryGetValue(spelling, out var parameter) ||
            declaration is not null && parameter.Name.Extent.StartOffset != declaration.ParameterOffset)
            return null;
        return new(origin, start, target, parameter, spellings);
    }

    private sealed record ParameterAnchor(ParsedReferenceSource Origin, SourceParameterDefinition.UseSite? Start,
        ReferenceTarget Target, ParameterAst Parameter, IReadOnlyDictionary<string, ParameterAst> Spellings);

    private static bool Matches(ReferenceTarget expected, ReferenceTarget? actual) =>
        actual is not null && ReferenceEquals(expected.Source, actual.Source) &&
        expected.Offset == actual.Offset && expected.IsScriptEntry == actual.IsScriptEntry;

    private sealed record ParameterReferenceWitness(Func<CancellationToken, Task<bool>> Confirm) : IDefinitionDiskWitness
    {
        public Task<bool> IsCurrentAsync(CancellationToken cancellationToken) => Confirm(cancellationToken);
    }
}
