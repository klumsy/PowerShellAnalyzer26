using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class LoadedCommandDefinition
{
    internal sealed record CallSite(string Name, HashSet<string> EarlierFunctions)
    {
        public bool MayBeShadowed(string name) => EarlierFunctions.Contains(name);
    }

    internal static CallSite? FindCall(string source, int offset, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if ((uint)offset > (uint)source.Length || source.Length > DiskSiblingSource.MaximumBytes ||
            PowerShellScriptParseService.ParseGuardedEditorSource(source, out var tokens, out var errors) is not { } script ||
            tokens.Any(item => item.Kind is TokenKind.Comment or TokenKind.StringLiteral or TokenKind.StringExpandable or
                TokenKind.HereStringLiteral or TokenKind.HereStringExpandable &&
                item.Extent.StartOffset <= offset && offset < item.Extent.EndOffset) ||
            script.Find(node => node is CommandAst { InvocationOperator: TokenKind.Unknown, CommandElements: [StringConstantExpressionAst
                { StringConstantType: StringConstantType.BareWord } word, ..] } &&
                word.Extent.StartOffset <= offset && offset <= word.Extent.EndOffset &&
                word.Value == word.Extent.Text && CommandSignatureContext.IsCommandName(word.Value),
                searchNestedScriptBlocks: true) is not CommandAst command)
        {
            return null;
        }

        token.ThrowIfCancellationRequested();
        var name = command.GetCommandName()!;
        var nameExtent = command.CommandElements[0].Extent;
        var nodes = EditorDraftScope.FindScopeNodes(script).ToArray();
        if (errors.Any(error => error.Extent.StartOffset < nameExtent.EndOffset && error.Extent.EndOffset >= nameExtent.StartOffset) ||
            EditorDraftScope.Find(script, command, nodes, tokens, errors) is not { HasPrecedingDotInvocation: false } scope ||
            script.Find(node => scope.MayRunBeforeCall(node) && EditorDraftScope.ChangesCommandBindings(node),
                searchNestedScriptBlocks: true) is not null)
        {
            return null;
        }

        var earlier = nodes.OfType<FunctionDefinitionAst>().Where(scope.MayPrecede)
            .Select(CommandSignatureContext.UnqualifiedName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new(name, earlier);
    }

    internal static Source? Capture(FunctionInfo function)
    {
        var declaration = function.ScriptBlock.Ast switch
        {
            FunctionDefinitionAst ast => ast,
            ScriptBlockAst { Parent: FunctionDefinitionAst ast } => ast,
            _ => null
        };
        if (declaration is null || declaration.IsWorkflow || !CommandSignatureContext.IsBareName(declaration.Name) ||
            declaration.Extent.File is not { } file || DiskSiblingSource.NormalizeLocalPath(file) is not { } path ||
            !IsScriptSource(path))
        {
            return null;
        }

        Ast root = declaration;
        while (root.Parent is { } parent)
        {
            root = parent;
        }
        if (root is not ScriptBlockAst || root.Extent.StartOffset != 0 ||
            root.Extent.EndOffset > DiskSiblingSource.MaximumBytes || root.Extent.File != file)
        {
            return null;
        }

        // This is the AST retained by the loaded function, not a parse of the current file.
        var text = root.Extent.Text;
        var start = declaration.Extent.StartOffset;
        var body = declaration.Body.Extent.StartOffset;
        var keyword = declaration.IsFilter ? "filter" : "function";
        if (start < 0 || start > body || body > text.Length ||
            !text.AsSpan(start, body - start).StartsWith(keyword, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var headerTail = text.AsSpan(start + keyword.Length, body - start - keyword.Length);
        var name = headerTail.TrimStart();
        if (name.Length == headerTail.Length || !name.StartsWith(declaration.Name, StringComparison.OrdinalIgnoreCase) ||
            name.Length > declaration.Name.Length && !char.IsWhiteSpace(name[declaration.Name.Length]) &&
            name[declaration.Name.Length] != '(')
        {
            return null;
        }

        return new(path, text, declaration.Name, body - name.Length);
    }

    private static bool IsScriptSource(string path) =>
        Path.GetExtension(path).Equals(".psm1", StringComparison.OrdinalIgnoreCase) ||
        Path.GetExtension(path).Equals(".ps1", StringComparison.OrdinalIgnoreCase);

    internal sealed record Source(string Path, string Text, string Name, int Offset)
    {
        public LoadedDefinitionLocation? Verify(CancellationToken token) =>
            DiskSiblingSource.Read(Path, token) is { } current && current.Text == Text
                ? new(new(Path, current.Text, 0), Name, Offset, new Witness(Path, current.Version))
                : null;
    }

    private sealed record Witness(string Path, DiskSiblingSource.Stamp Stamp) : IDefinitionDiskWitness
    {
        public Task<bool> IsCurrentAsync(CancellationToken cancellationToken) =>
            Task.Run(() => DiskSiblingSource.IsCurrent(Path, Stamp, cancellationToken), cancellationToken);
    }
}
