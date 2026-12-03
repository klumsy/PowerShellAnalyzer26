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

        var anchor = ReadReferenceDeclaration(origin, request.Origin.Text, request.Caret) is { } declaration
            ? new ReferenceTarget(request.Origin, declaration.Text, declaration.Extent.StartOffset, null)
            : await ResolveReferenceCallAsync(request.Origin, origin.Script.FindAll(IsReferenceCall, true)
                .Cast<CommandAst>().Select(GetReferenceWord)
                .FirstOrDefault(word => ContainsOffset(word.Extent, request.Caret)), request, cancellationToken).ConfigureAwait(false);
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
        foreach (var source in request.Sources.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!source.Text.Contains(name.Text, StringComparison.OrdinalIgnoreCase))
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
                if (!word.Value.AsSpan(word.Value.LastIndexOf('\\') + 1).Equals(name.Text, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (++candidates > MaxReferenceCandidates)
                {
                    limited = true;
                    break;
                }
                var binding = await ResolveReferenceCallAsync(source, word, request, cancellationToken).ConfigureAwait(false);
                if (binding is not null && ReferenceEquals(binding.Source, anchor.Source) && binding.Offset == anchor.Offset)
                    entries.Add(ReferenceRow(source, word.Extent, false, binding.Witness));
                else if (binding is null)
                    unresolvedCalls++;
            }
            if (candidates > MaxReferenceCandidates)
                break;
        }
        if (anchor.Witness is { } witness && !await witness.IsCurrentAsync(cancellationToken).ConfigureAwait(false))
            return null;
        return new WorkspaceReferences(name.Text, entries, skipped, limited, anchor.Witness) { UnresolvedCalls = unresolvedCalls };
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
                return FindTarget(companion.Target, companion.Target.SourcePath, companion.Offset, companion.DiskWitness, isScriptEntry: true);
        }

        if (word is not StringConstantExpressionAst commandName) return null;

        if (await GetBufferDefinitionAsync(source.Text, offset, workspace, token).ConfigureAwait(false) is { } local)
            return WorkspaceModuleCompletion.MaskLocalUsingPreamble(source.Text) is not null
                ? null : new(source, local.Name, local.NameOffset, local.ImportWitness);
        if (workspace is null || !usesImports)
            return null;
        if (await GetDotSourcedDefinitionAsync(workspace, token).ConfigureAwait(false) is { } helper)
            return FindTarget(helper.Target, helper.Name, helper.NameOffset, helper.DiskWitness);
        if (await GetWorkspaceModuleDefinitionAsync(
                new(workspace.WorkspaceRoot, workspace.Caller, offset, workspace.OpenScripts), token).ConfigureAwait(false) is { IsLoaded: false } module &&
            (parameter || commandName.Value.AsSpan(commandName.Value.LastIndexOf('\\') + 1).Equals(module.Name, StringComparison.OrdinalIgnoreCase)))
            return FindTarget(module.Target, module.Name, module.NameOffset, module.DiskWitness);
        return null;

        ReferenceTarget? FindTarget(WorkspaceScriptSnapshot target, string name, int nameOffset, IDefinitionDiskWitness? witness,
            bool isScriptEntry = false) =>
            request.Sources.Entries.FirstOrDefault(entry => ReferencePathsEqual(entry.Path, target.SourcePath) &&
                entry.Text == target.Text) is { } matching ? new(matching, name, nameOffset, witness, isScriptEntry) : null;
    }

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
    private sealed record ReferenceTarget(WorkspaceSource Source, string Name, int Offset, IDefinitionDiskWitness? Witness, bool IsScriptEntry = false);
}
