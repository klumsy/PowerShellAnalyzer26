using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public Task<WorkspaceReferences?> FindWorkspaceTypeReferencesAsync(WorkspaceReferenceRequest request,
        CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        var token = cancellationToken;
        var originPreamble = WorkspaceModuleCompletion.MaskWorkspacePreamble(request.Origin.Text);
        if (SourceTypeDefinitionResolver.ReadDocument(originPreamble?.Text ?? request.Origin.Text) is not { } origin)
            return null;
        var originUse = SourceTypeDefinitionResolver.ReadSites(origin, token, request.Caret).FirstOrDefault();
        var originLocalTypes = originUse is null ? SourceTypeDefinitionResolver.Bind(origin, null, token) : null;
        var localDeclaration = originLocalTypes is null ? null : SourceTypeDefinitionResolver.DeclarationAt(originLocalTypes, request.Caret);
        if (originUse?.Reference.TypeName is null && localDeclaration is null) return null;

        var originWorkspace = WorkspaceFor(request.Origin, request.Caret);
        if (await ReadSourceTypeImportsAsync(originWorkspace, originPreamble, token).ConfigureAwait(false) is not { } originBinding ||
            SourceTypeDefinitionResolver.Bind(origin, originBinding.Imports, token) is not { } originTypes)
            return null;
        var symbol = originUse is not null ? SourceTypeDefinitionResolver.Resolve(origin, originUse.Reference, originTypes, token)
            : SourceTypeDefinitionResolver.DeclarationAt(originTypes, request.Caret);
        if (symbol is null || SourceFor(request.Origin, symbol.Location) is not { } declarationSource) return null;
        var anchor = WitnessSourceTypeReceiver(originBinding.Witness, originUse?.Reference.UnboundReceiver);
        if (anchor is not null && !await anchor.IsCurrentAsync(token).ConfigureAwait(false)) return null;

        var name = symbol.Location.Name;
        var dot = name.LastIndexOf('.');
        var member = dot >= 0;
        var spelling = name[(dot + 1)..];
        var entries = new List<WorkspaceReference>
        {
            ReferenceRow(declarationSource, symbol.Extent, true, anchor) with { TypeAccess = member ? "Member declaration" : "Type declaration" }
        };
        // Keep the queried site even when the workspace candidate limit is hit elsewhere.
        var selectedUse = originUse is not null && (originUse.Reference.Member is not null) == member ? originUse : null;
        if (selectedUse is not null) entries.Add(ReferenceUse(request.Origin, selectedUse, anchor));
        var skipped = request.Sources.SkippedSources;
        var limited = request.Sources.LimitReached;
        var unresolved = 0;
        var candidates = 0;
        foreach (var source in request.Sources.Entries.OrderBy(source => ReferenceEquals(source, request.Origin) ? 0 :
            ReferenceEquals(source, declarationSource) ? 1 : 2))
        {
            token.ThrowIfCancellationRequested();
            if (!source.Text.Contains(spelling, StringComparison.OrdinalIgnoreCase)) continue;
            var isOrigin = ReferenceEquals(source, request.Origin);
            var preamble = isOrigin ? originPreamble : WorkspaceModuleCompletion.MaskWorkspacePreamble(source.Text);
            var parsed = isOrigin ? origin : SourceTypeDefinitionResolver.ReadDocument(preamble?.Text ?? source.Text);
            if (parsed is null)
            {
                skipped++;
                continue;
            }
            using var sites = SourceTypeDefinitionResolver.ReadSites(parsed, token, name: spelling, membersOnly: member)
                .Where(site => (site.Reference.Member is not null) == member).GetEnumerator();
            if (!sites.MoveNext()) continue;
            var binding = isOrigin ? originBinding : await ReadSourceTypeImportsAsync(WorkspaceFor(source, sites.Current.Extent.StartOffset),
                preamble, token).ConfigureAwait(false);
            var types = isOrigin ? originTypes : binding is not null ? SourceTypeDefinitionResolver.Bind(parsed, binding.Imports, token) : null;
            if (binding is null || types is null || !isOrigin && binding.Witness is { } import && !await import.IsCurrentAsync(token).ConfigureAwait(false))
            {
                skipped++;
                continue;
            }

            var visited = new HashSet<int>();
            var receivers = new Dictionary<string, (IDefinitionDiskWitness? Witness, bool Current)>(StringComparer.OrdinalIgnoreCase);
            var verified = new List<WorkspaceReference>();
            do
            {
                token.ThrowIfCancellationRequested();
                var site = sites.Current;
                if (!visited.Add(site.Extent.StartOffset) || isOrigin && selectedUse?.Extent.StartOffset == site.Extent.StartOffset) continue;
                if (site.Reference.TypeName is not { } receiverType || !types.ContainsKey(receiverType))
                {
                    unresolved++;
                    continue;
                }
                if (++candidates > MaxReferenceCandidates)
                {
                    limited = true;
                    break;
                }
                if (SourceTypeDefinitionResolver.Resolve(parsed, site.Reference, types, token) is not { } target)
                {
                    unresolved++;
                    continue;
                }
                if (!ReferenceEquals(SourceFor(source, target.Location), declarationSource) || target.Location.Offset != symbol.Location.Offset)
                    continue;
                var witness = binding.Witness;
                if (site.Reference.UnboundReceiver is { } receiver)
                {
                    if (!receivers.TryGetValue(receiver.UserPath, out var cached))
                    {
                        // The file's import witness was checked above; cache only the live receiver probe.
                        var probe = WitnessSourceTypeReceiver(null, receiver)!;
                        cached = (WitnessSourceTypeReceiver(witness, receiver), await probe.IsCurrentAsync(token).ConfigureAwait(false));
                        receivers.Add(receiver.UserPath, cached);
                    }
                    if (!cached.Current) { unresolved++; continue; }
                    witness = cached.Witness;
                }
                verified.Add(ReferenceUse(source, site, witness));
            } while (sites.MoveNext());
            entries.AddRange(verified.OrderBy(site => site.Offset));
            if (candidates > MaxReferenceCandidates) break;
        }

        if (anchor is not null && !await anchor.IsCurrentAsync(token).ConfigureAwait(false)) return null;
        return new WorkspaceReferences(name, entries.ToArray(), skipped, limited, anchor)
        {
            IsSourceType = true, UnresolvedTypeSites = unresolved
        };

        WorkspaceReference ReferenceUse(WorkspaceSource source, SourceTypeDefinitionResolver.Site site, IDefinitionDiskWitness? witness) =>
            ReferenceRow(source, site.Extent, false, witness, centerPreview: site.Extent.StartColumnNumber > 50) with
            {
                TypeAccess = member ? "Member reference" : "Type reference"
            };

        WorkspaceCompletionRequest? WorkspaceFor(WorkspaceSource source, int caret) => request.Root is { } root && source.Path is { } path
            ? new(root, new(path, source.Text, 0), caret, request.OpenScripts.Where(open => !ReferencePathsEqual(path, open.SourcePath)).ToArray())
            : null;

        WorkspaceSource? SourceFor(WorkspaceSource source, SourceTypeDefinitionLocation location) => location.Target is { } target
            ? request.Sources.Entries.FirstOrDefault(other => ReferencePathsEqual(other.Path, target.SourcePath) && other.Text == target.Text)
            : source;
    }, cancellationToken);
}
