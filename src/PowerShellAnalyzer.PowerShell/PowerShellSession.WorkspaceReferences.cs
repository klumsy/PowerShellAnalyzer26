using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private const int MaxReferenceCandidates = 256;

    public Task<WorkspaceReferences?> FindWorkspaceReferencesAsync(WorkspaceReferenceRequest request,
        CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        if (ParseReferenceSource(request.Origin.Text) is not { } origin)
            return null;

        var declaration = ReadReferenceDeclaration(origin, request.Origin.Text, request.Caret);
        var originWord = declaration is not null ? null : origin.Script.FindAll(IsReferenceCall, true)
                .Cast<CommandAst>().Select(GetReferenceWord)
                .FirstOrDefault(word => ContainsOffset(word.Extent, request.Caret));
        var anchor = declaration is not null ? new ReferenceTarget(request.Origin, declaration.Text, declaration.Extent.StartOffset, null)
            : await ResolveReferenceCallAsync(request.Origin, originWord, request, cancellationToken).ConfigureAwait(false);
        if (anchor is null || ParseReferenceSource(anchor.Source.Text) is not { } target ||
            ReadReferenceDeclaration(target, anchor.Source.Text, anchor.Offset) is not { } name ||
            name.Extent.StartOffset != anchor.Offset ||
            !name.Text.Equals(anchor.Name, StringComparison.OrdinalIgnoreCase))
            return null;

        var entries = new List<WorkspaceReference>
        {
            ReferenceRow(anchor.Source, name.Extent, true, anchor.Witness)
        };
        var skipped = request.Sources.SkippedSources;
        var limited = request.Sources.LimitReached;
        var candidates = 0;
        var unresolvedCalls = 0;
        WorkspaceModuleRenameScope? renameScope = null;
        var ambiguousRenameScope = false;
        var imported = new List<(WorkspaceSource Source, StringConstantExpressionAst Word)>();
        var canSearchImports = request.Root is { } root && anchor.Source.Path is { } targetPath &&
            WorkspaceModuleExports.IsInside(root, targetPath);
        if (originWord is not null) AddSite(request.Origin, originWord, anchor);
        foreach (var source in request.Sources.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var mayImport = canSearchImports && source.Path is not null && HasModuleImportSyntax(source.Text);
            if (!mayImport && !source.Text.Contains(name.Text, StringComparison.OrdinalIgnoreCase))
                continue;
            var parsed = ReferenceEquals(source, request.Origin) ? origin :
                ReferenceEquals(source, anchor.Source) ? target : ParseReferenceSource(source.Text);
            if (parsed is null)
            {
                skipped++;
                continue;
            }
            foreach (var command in parsed.Script.FindAll(IsReferenceCall, true).Cast<CommandAst>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var word = GetReferenceWord(command);
                if (ReferenceEquals(word, originWord)) continue;
                if (!word.Value.AsSpan(word.Value.LastIndexOf('\\') + 1).Equals(name.Text, StringComparison.OrdinalIgnoreCase))
                {
                    // A different spelling is a candidate, not an unresolved call. Check it only
                    // against a verified import, and leave direct references first in the scan budget.
                    if (mayImport && !SameName(word.Value, "Import-Module"))
                    {
                        if (imported.Count < MaxReferenceCandidates) imported.Add((source, word));
                        else limited = true;
                    }
                    continue;
                }
                if (++candidates > MaxReferenceCandidates)
                {
                    limited = true;
                    break;
                }
                var binding = await ResolveReferenceCallAsync(source, word, request, cancellationToken).ConfigureAwait(false);
                if (binding is null) unresolvedCalls++;
                else AddSite(source, word, binding);
            }
            if (candidates > MaxReferenceCandidates)
                break;
        }
        foreach (var (source, word) in imported)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++candidates > MaxReferenceCandidates)
            {
                limited = true;
                break;
            }
            if (await ResolveImportedReferenceAsync(source, word.Extent.StartOffset, request, cancellationToken).ConfigureAwait(false) is { } binding)
                AddSite(source, word, binding);
        }
        if (anchor.Witness is { } witness && !await witness.IsCurrentAsync(cancellationToken).ConfigureAwait(false))
            return null;
        var sitesInOrder = entries.Skip(1).ToLookup(site => site.Source, ReferenceEqualityComparer.Instance);
        return new WorkspaceReferences(name.Text, [entries[0], .. request.Sources.Entries.SelectMany(source => sitesInOrder[source].OrderBy(site => site.Offset))],
            skipped, limited, anchor.Witness)
        {
            UnresolvedCalls = unresolvedCalls,
            IsModuleExport = anchor.ModuleImport is not null || entries.Any(entry => entry.ModuleImport is not null),
            ModuleRenameScope = ambiguousRenameScope ? null : renameScope
        };

        void AddSite(WorkspaceSource source, StringConstantExpressionAst word, ReferenceTarget binding)
        {
            if (!ReferenceEquals(binding.Source, anchor.Source) || binding.Offset != anchor.Offset) return;
            entries.Add(ReferenceRow(source, word.Extent, false, binding.Witness) with { ModuleImport = binding.ModuleImport });
            if (binding.ModuleImport is null) return;
            if (binding.RenameScope is not { } scope || renameScope is not null && !SameRenameScope(renameScope, scope))
                ambiguousRenameScope = true;
            else
                renameScope ??= scope;
        }
    }, cancellationToken);

    private async Task<ReferenceTarget?> ResolveReferenceCallAsync(WorkspaceSource source, CommandElementAst? word,
        WorkspaceReferenceRequest request, CancellationToken token, bool parameter = false)
    {
        if (word is null)
            return null;
        var offset = word.Extent.StartOffset;
        var usesImports = PowerShellScriptParseService.MightImportWorkspaceModule(source.Text);
        var callsScript = parameter && PowerShellScriptParseService.MightNavigateToWorkspaceScript(source.Text, offset);
        DotSourcedDefinitionRequest? workspace = null;
        if ((usesImports || callsScript) && request.Root is { } root && source.Path is { } path)
        {
            workspace = new(root, new(path, source.Text, 0), offset,
                request.OpenScripts.Where(open => !ReferencePathsEqual(path, open.SourcePath)).ToArray());
            if (callsScript && await GetWorkspaceScriptDefinitionAsync(new(root, workspace.Caller, offset, workspace.OpenScripts), token)
                .ConfigureAwait(false) is { } companion)
                return FindReferenceTarget(request, companion.Target, companion.Target.SourcePath, companion.Offset,
                    companion.DiskWitness, isScriptEntry: true);
        }

        if (word is not StringConstantExpressionAst) return null;

        if (await GetBufferDefinitionAsync(source.Text, offset, workspace, token).ConfigureAwait(false) is { } local)
            return WorkspaceModuleCompletion.MaskLocalUsingPreamble(source.Text) is not null
                ? null : new(source, local.Name, local.NameOffset, local.ImportWitness);
        if (workspace is null || !usesImports)
            return null;
        if (await GetDotSourcedDefinitionAsync(workspace, token).ConfigureAwait(false) is { } helper)
            return FindReferenceTarget(request, helper.Target, helper.Name, helper.NameOffset, helper.DiskWitness);
        return await ResolveImportedReferenceAsync(source, offset, request, token).ConfigureAwait(false);
    }

    private async Task<ReferenceTarget?> ResolveImportedReferenceAsync(WorkspaceSource source, int offset,
        WorkspaceReferenceRequest request, CancellationToken token)
    {
        if (request.Root is not { } root || source.Path is not { } path) return null;
        var workspace = new WorkspaceCompletionRequest(root, new(path, source.Text, 0), offset,
            request.OpenScripts.Where(open => !ReferencePathsEqual(path, open.SourcePath)).ToArray());
        return await FindWorkspaceModuleDefinitionAsync(workspace, token, allowCapturedPipeline: true).ConfigureAwait(false) is { IsLoaded: false } module
            ? FindReferenceTarget(request, module.Target, module.Name, module.NameOffset, module.DiskWitness,
                moduleImport: module.ImportKind, renameScope: module.RenameScope) : null;
    }

    private static ReferenceTarget? FindReferenceTarget(WorkspaceReferenceRequest request, WorkspaceScriptSnapshot target,
        string name, int offset, IDefinitionDiskWitness? witness, bool isScriptEntry = false, WorkspaceModuleImportKind? moduleImport = null,
        WorkspaceModuleRenameScope? renameScope = null) =>
        request.Sources.Entries.FirstOrDefault(entry => ReferencePathsEqual(entry.Path, target.SourcePath) && entry.Text == target.Text)
            is { } matching ? new(matching, name, offset, witness, isScriptEntry, moduleImport, renameScope) : null;

    private static bool SameRenameScope(WorkspaceModuleRenameScope left, WorkspaceModuleRenameScope right) =>
        ReferencePathsEqual(left.RootScriptPath, right.RootScriptPath) && left.Sources.Count == right.Sources.Count &&
        left.Sources.All(source => right.Sources.Any(other => ReferencePathsEqual(source.SourcePath, other.SourcePath) &&
            source.Text == other.Text));

    private static bool HasModuleImportSyntax(string text) => text.Contains("Import-Module", StringComparison.OrdinalIgnoreCase) ||
        (text.Contains("using", StringComparison.OrdinalIgnoreCase) && text.Contains("module", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("#requires", StringComparison.OrdinalIgnoreCase) && text.Contains("-Modules", StringComparison.OrdinalIgnoreCase)) &&
        WorkspaceModuleCompletion.MaskWorkspacePreamble(text) is { } preamble &&
        (preamble.Imports.Count > 0 || preamble.Requirements?.Modules.Length > 0);

    private static bool ReferencePathsEqual(string? left, string right) =>
        string.Equals(left, right, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static ParsedReferenceSource? ParseReferenceSource(string source) =>
        PowerShellScriptParseService.ParseGuardedEditorSource(PowerShellScriptParseService.MaskWorkspaceModulePreamble(source),
            out var tokens, out var errors) is { } script ? new(script, tokens, errors) : null;

    private static Token? ReadReferenceDeclaration(ParsedReferenceSource source, string text, int caret) =>
        source.Script.FindAll(ast => ast is FunctionDefinitionAst { IsWorkflow: false, Parent: not FunctionMemberAst } function &&
                ContainsOffset(function.Extent, caret), true).Cast<FunctionDefinitionAst>()
            .Select(function => CommandSignatureContext.GetFunctionNameToken(function, source.Tokens))
            .FirstOrDefault(token => token is not null && ContainsOffset(token.Extent, caret) &&
                CommandSignatureContext.IsBareName(token.Text) &&
                text.AsSpan(token.Extent.StartOffset, token.Text.Length).SequenceEqual(token.Text) &&
                !source.Errors.Any(error => error.Extent.StartOffset < token.Extent.EndOffset &&
                    error.Extent.EndOffset >= token.Extent.StartOffset));

    private static bool IsReferenceCall(Ast ast) =>
        ast is CommandAst { InvocationOperator: TokenKind.Unknown, CommandElements: [StringConstantExpressionAst
            { StringConstantType: StringConstantType.BareWord } name, ..] } &&
        name.Value == name.Extent.Text && CommandSignatureContext.IsCommandName(name.Value);

    private static StringConstantExpressionAst GetReferenceWord(CommandAst command) =>
        (StringConstantExpressionAst)command.CommandElements[0];

    private static bool ContainsOffset(IScriptExtent extent, int offset) =>
        extent.StartOffset <= offset && offset <= extent.EndOffset;

    private static WorkspaceReference ReferenceRow(WorkspaceSource source, IScriptExtent extent, bool declaration,
        IDefinitionDiskWitness? witness, int? lengthOverride = null, bool centerPreview = false)
    {
        var lineStart = extent.StartOffset - extent.StartColumnNumber + 1;
        var start = centerPreview ? Math.Max(lineStart, extent.StartOffset - 28) : lineStart;
        if (start > lineStart && char.IsLowSurrogate(source.Text[start])) start--;
        var length = Math.Min(200, source.Text.Length - start);
        var preview = source.Text.AsSpan(start, length);
        var newline = preview.IndexOfAny('\r', '\n');
        if (newline >= 0)
            preview = preview[..newline];
        return new(source, extent.StartOffset, lengthOverride ?? extent.EndOffset - extent.StartOffset, extent.StartLineNumber,
            extent.StartColumnNumber, (start > lineStart ? "..." : "") + preview.Trim().ToString(), declaration, witness);
    }

    private sealed record ParsedReferenceSource(ScriptBlockAst Script, Token[] Tokens, ParseError[] Errors);
    private sealed record ReferenceTarget(WorkspaceSource Source, string Name, int Offset, IDefinitionDiskWitness? Witness,
        bool IsScriptEntry = false, WorkspaceModuleImportKind? ModuleImport = null, WorkspaceModuleRenameScope? RenameScope = null);
}
