using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private const int MaxOutgoingCallCandidates = 96;

    public Task<WorkspaceCallHierarchy?> GetWorkspaceCallHierarchyAsync(WorkspaceReferenceRequest request,
        CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        var parsedSources = new Dictionary<WorkspaceSource, ParsedReferenceSource?>(ReferenceEqualityComparer.Instance);
        var candidates = new Dictionary<WorkspaceSource, LexicalCallCandidates>(ReferenceEqualityComparer.Instance);
        var references = await FindWorkspaceReferencesAsync(request, cancellationToken).ConfigureAwait(false);
        var fromCandidate = references is null;
        if (references is null)
        {
            if (Parse(request.Origin) is not { } origin ||
                origin.Script.FindAll(IsReferenceCall, true).Cast<CommandAst>().FirstOrDefault(call =>
                    ContainsOffset(GetReferenceWord(call).Extent, request.Caret)) is not { } call ||
                Candidate(request.Origin, call) is not { } declaration)
                return null;
            references = await FindWorkspaceReferencesAsync(request with { Caret = declaration.Extent.StartOffset },
                cancellationToken).ConfigureAwait(false);
            if (references is null) return null;
        }

        var anchor = references.Entries[0];
        if (Parse(anchor.Source) is not { } script ||
            ReadReferenceDeclaration(script, anchor.Source.Text, anchor.Offset) is not { } name)
            return null;

        var scope = script.Script.FindAll(ast => ast is FunctionDefinitionAst { Parent: not FunctionMemberAst } function &&
                ContainsOffset(function.Extent, name.Extent.StartOffset), true)
            .Cast<FunctionDefinitionAst>()
            .FirstOrDefault(function => CommandSignatureContext.GetFunctionNameToken(function, script.Tokens)?.Extent.StartOffset == anchor.Offset);
        if (scope is null)
            return null;

        var incoming = new List<(string Name, WorkspaceReference? Declaration, WorkspaceReference Site)>();
        foreach (var sourceGroup in references.Entries.Skip(1).GroupBy(site => site.Source))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Parse(sourceGroup.Key) is not { } source) continue;
            var sites = source.Script.FindAll(IsReferenceCall, true).Cast<CommandAst>()
                .ToLookup(call => GetReferenceWord(call).Extent.StartOffset);
            foreach (var reference in sourceGroup)
            {
                if (sites[reference.Offset].FirstOrDefault() is { } call)
                    AddIncoming(sourceGroup.Key, call, reference);
            }
        }

        var outgoing = new List<(string Name, WorkspaceReference? Declaration, WorkspaceReference Site)>();
        var attempted = 0;
        var unresolved = 0;
        var limited = references.LimitReached;
        var verified = references.Entries.Skip(1).Where(site => ReferenceEquals(site.Source, anchor.Source))
            .Select(site => site.Offset).ToHashSet();
        var suggested = 0;
        foreach (var call in script.Script.FindAll(IsReferenceCall, true).Cast<CommandAst>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var word = GetReferenceWord(call);
            if (verified.Contains(word.Extent.StartOffset) || !word.Value.Equals(name.Text, StringComparison.OrdinalIgnoreCase))
                continue;
            if (Candidate(anchor.Source, call)?.Extent.StartOffset != anchor.Offset) continue;
            if (++suggested > MaxOutgoingCallCandidates)
            {
                limited = true;
                break;
            }
            AddIncoming(anchor.Source, call, ReferenceRow(anchor.Source, word.Extent, false, null) with { IsSourceCandidate = true });
        }

        foreach (var call in scope.Body.FindAll(IsReferenceCall, true).Cast<CommandAst>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ReferenceEquals(OwnerOf(call), scope)) continue;
            if (++attempted > MaxOutgoingCallCandidates)
            {
                limited = true;
                break;
            }

            var word = GetReferenceWord(call);
            if (await ResolveReferenceCallAsync(anchor.Source, word, request, cancellationToken).ConfigureAwait(false) is { } target &&
                Parse(target.Source) is { } parsed && ReadReferenceDeclaration(parsed, target.Source.Text, target.Offset) is { } token &&
                token.Extent.StartOffset == target.Offset && token.Text.Equals(target.Name, StringComparison.OrdinalIgnoreCase))
                outgoing.Add((token.Text, ReferenceRow(target.Source, token.Extent, true, target.Witness),
                    ReferenceRow(anchor.Source, word.Extent, false, target.Witness) with { ModuleImport = target.ModuleImport }));
            else if (Candidate(anchor.Source, call) is { } lexical)
                outgoing.Add((lexical.Text, ReferenceRow(anchor.Source, lexical.Extent, true, null),
                    ReferenceRow(anchor.Source, word.Extent, false, null) with { IsSourceCandidate = true }));
            else
                unresolved++;
        }

        if (anchor.Witness is { } anchorWitness && !await anchorWitness.IsCurrentAsync(cancellationToken).ConfigureAwait(false))
            return null;
        return new WorkspaceCallHierarchy(name.Text, anchor, Group(incoming), Group(outgoing),
            Math.Max(0, references.UnresolvedCalls - Math.Min(suggested, MaxOutgoingCallCandidates)),
            unresolved, references.SkippedSources, limited, fromCandidate);

        void AddIncoming(WorkspaceSource source, CommandAst call, WorkspaceReference reference)
        {
            var owner = OwnerOf(call);
            if (owner is FunctionDefinitionAst function && TryDeclaration(source, function, reference.Witness) is { } caller)
                incoming.Add((function.Name, caller, reference));
            else
                incoming.Add((owner is null ? "Script body" : "Other scope", null, reference));
        }

        Token? Candidate(WorkspaceSource source, CommandAst call)
        {
            if (!candidates.TryGetValue(source, out var lookup) && Parse(source) is { } parsed)
                candidates[source] = lookup = new(parsed);
            return lookup?.Find(call);
        }

        ParsedReferenceSource? Parse(WorkspaceSource source)
        {
            if (!parsedSources.TryGetValue(source, out var parsed))
                parsedSources.Add(source, parsed = ParseReferenceSource(source.Text));
            return parsed;
        }

        WorkspaceReference? TryDeclaration(WorkspaceSource source, FunctionDefinitionAst function, IDefinitionDiskWitness? witness) =>
            Parse(source) is { } parsed && CommandSignatureContext.GetFunctionNameToken(function, parsed.Tokens) is { } candidate &&
            ReadReferenceDeclaration(parsed, source.Text, candidate.Extent.StartOffset) is { } verified &&
            candidate.Extent.StartOffset == verified.Extent.StartOffset
                ? ReferenceRow(source, verified.Extent, true, witness) : null;
    }, cancellationToken);

    private static Ast? OwnerOf(Ast node)
    {
        for (var parent = node.Parent; parent is not null; parent = parent.Parent)
            if (parent is FunctionDefinitionAst or FunctionMemberAst) return parent;
        return null;
    }

    // PowerShell functions use dynamic scope. A same-file candidate identifies an
    // exact declaration in the draft, not a promise about who will call it at runtime.
    private sealed class LexicalCallCandidates
    {
        private readonly ParsedReferenceSource _source;
        private readonly ILookup<string, FunctionDefinitionAst>? _definitions;

        internal LexicalCallCandidates(ParsedReferenceSource source)
        {
            _source = source;
            if (source.Errors.Length != 0 || source.Script.Find(node => EditorDraftScope.ChangesCommandBindings(node) ||
                    node is CommandAst { InvocationOperator: TokenKind.Dot }, true) is not null)
                return;
            _definitions = source.Script.FindAll(node => node is FunctionDefinitionAst { Parent: not FunctionMemberAst }, true)
                .Cast<FunctionDefinitionAst>().ToLookup(CommandSignatureContext.UnqualifiedName, StringComparer.OrdinalIgnoreCase);
        }

        internal Token? Find(CommandAst call)
        {
            if (_definitions is null || !CommandSignatureContext.IsBareName(GetReferenceWord(call).Value) ||
                EditorDraftScope.FindInvocationBody(_source.Script, call, _source.Tokens, _source.Errors, allowNamedBlocks: true)
                    is not { Scope.Parent: FunctionDefinitionAst owner } ||
                _definitions[GetReferenceWord(call).Value].Take(2).ToArray() is not
                    [FunctionDefinitionAst { IsWorkflow: false, Parent: NamedBlockAst { Unnamed: true } parent } declaration] ||
                CommandSignatureContext.GetFunctionNameToken(declaration, _source.Tokens) is not { } name ||
                name.Text != declaration.Name || !CommandSignatureContext.IsBareName(name.Text))
                return null;

            for (Ast? enclosing = owner.Parent; enclosing is not null; enclosing = enclosing.Parent)
                if (ReferenceEquals(enclosing, parent)) return name;
            return null;
        }
    }

    private static WorkspaceCallGroup[] Group(List<(string Name, WorkspaceReference? Declaration, WorkspaceReference Site)> calls) =>
        calls.GroupBy(call => (call.Name, Source: call.Declaration?.Source ?? call.Site.Source,
                Offset: call.Declaration?.Offset ?? -1))
            .Select(group => new WorkspaceCallGroup(group.Key.Name, group.First().Declaration,
                group.OrderBy(call => call.Site.Offset).Select(call => call.Site).ToArray()))
            .OrderBy(group => group.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(group => group.Location, StringComparer.OrdinalIgnoreCase)
            .ToArray();
}
