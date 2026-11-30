using System.Management.Automation.Language;
using System.Text.RegularExpressions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class DotSourcedDefinitionResolver
{
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly Regex SiblingName = new(
        @"\A/[A-Za-z0-9_][A-Za-z0-9_.-]*\.ps1\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static DotSourcedDefinitionLocation? Resolve(DotSourcedDefinitionRequest request, CancellationToken cancellationToken)
    {
        if (FindCallSite(request.WorkspaceRoot, request.Caller, request.CaretOffset,
                allowLocalDeclarations: false, cancellationToken) is not { } site ||
            request.CaretOffset < site.Name.Extent.StartOffset || request.CaretOffset > site.Name.Extent.EndOffset ||
            ReadSibling(site, request.OpenScripts, cancellationToken) is not { } sibling)
        {
            return null;
        }

        var matches = sibling.Declarations.Where(declaration =>
            declaration.Definition.Name.Equals(site.Name.Value, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return matches is [var match]
            ? new DotSourcedDefinitionLocation(sibling.Snapshot, match.NameToken.Text, match.NameToken.Extent.StartOffset)
            : null;
    }

    internal static bool MayReferenceSibling(string source) => source.Contains("PSScriptRoot", StringComparison.OrdinalIgnoreCase);

    internal static CallSite? FindCallSite(string workspaceRoot, WorkspaceScriptSnapshot caller, int caret,
        bool allowLocalDeclarations, CancellationToken cancellationToken)
    {
        if ((uint)caret > (uint)caller.Text.Length || !MayReferenceSibling(caller.Text) ||
            NormalizeLocalPath(workspaceRoot) is not { } workspace ||
            NormalizeLocalPath(caller.SourcePath) is not { } callerPath ||
            !Path.GetExtension(callerPath).Equals(".ps1", StringComparison.OrdinalIgnoreCase) ||
            !IsWithinWorkspace(workspace, callerPath) ||
            ParseScript(caller.Text, out var tokens, out var errors) is not { EndBlock.Statements: [var prologue, _, ..] } script ||
            GetDirectCommand(prologue) is not { InvocationOperator: TokenKind.Dot, CommandElements: [ExpandableStringExpressionAst path] } ||
            GetSiblingName(path) is not { } sibling)
        {
            return null;
        }

        var localNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var statements = script.EndBlock!.Statements;
        var useIndex = 1;
        while (allowLocalDeclarations && useIndex < statements.Count && statements[useIndex] is FunctionDefinitionAst definition)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ReadDeclaration(script, definition, tokens, errors) is null)
            {
                return null;
            }
            localNames.Add(definition.Name);
            useIndex++;
        }

        if (useIndex == statements.Count ||
            GetDirectCommand(statements[useIndex]) is not { InvocationOperator: TokenKind.Unknown } command ||
            command.CommandElements[0] is not StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } name ||
            name.Value != name.Extent.Text || !CommandSignatureContext.IsCommandName(name.Value) || name.Value.Contains('\\') ||
            caret < name.Extent.StartOffset || caret > command.Extent.EndOffset)
        {
            return null;
        }

        var siblingPath = Path.Combine(Path.GetDirectoryName(callerPath)!, sibling);
        if (Paths.Equals(callerPath, siblingPath) || !IsWithinWorkspace(workspace, siblingPath))
        {
            return null;
        }

        return new(callerPath, siblingPath, script, tokens, command, name, localNames);
    }

    internal static SiblingScript? ReadSibling(
        CallSite site, IReadOnlyList<WorkspaceScriptSnapshot> snapshots, CancellationToken cancellationToken, bool allowDisk = false)
    {
        var targets = snapshots.Where(snapshot => Paths.Equals(site.SiblingPath, NormalizeLocalPath(snapshot.SourcePath)))
            .Take(2).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        if (targets.Length > 1 || targets.Length == 1 && !IsOrdinarySiblingPair(site.CallerPath, site.SiblingPath))
        {
            return null;
        }

        var target = targets.SingleOrDefault();
        DiskSiblingSource.Stamp? diskVersion = null;
        // A present buffer is authoritative, even if dirty, invalid, or empty.
        if (target is null && allowDisk && DiskSiblingSource.IsOrdinaryFile(site.CallerPath, cancellationToken) &&
            DiskSiblingSource.Read(site.SiblingPath, cancellationToken) is { } disk)
        {
            target = new(site.SiblingPath, disk.Text, 0);
            diskVersion = disk.Version;
        }
        if (target is null || ParseScript(target.Text, out var tokens, out var errors) is not { EndBlock: { } body } helper)
        {
            return null;
        }

        var declarations = new List<Declaration>(body.Statements.Count);
        foreach (var statement in body.Statements)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (statement is not FunctionDefinitionAst definition ||
                ReadDeclaration(helper, definition, tokens, errors) is not { } declaration)
            {
                return null;
            }

            declarations.Add(declaration);
        }

        return new(target, declarations, diskVersion);
    }

    private static Declaration? ReadDeclaration(ScriptBlockAst script, FunctionDefinitionAst definition,
        Token[] tokens, ParseError[] errors) =>
        CommandSignatureContext.GetFunctionNameToken(definition, tokens) is { } name &&
        CommandSignatureContext.IsRootDeclaration(script, definition, name, tokens, errors, script.Extent.EndOffset)
            ? new(definition, name) : null;

    internal sealed record CallSite(string CallerPath, string SiblingPath, ScriptBlockAst Script, Token[] Tokens,
        CommandAst Command, StringConstantExpressionAst Name, IReadOnlySet<string> LocalNames);

    internal sealed record Declaration(FunctionDefinitionAst Definition, Token NameToken);

    internal sealed record SiblingScript(WorkspaceScriptSnapshot Snapshot, IReadOnlyList<Declaration> Declarations, DiskSiblingSource.Stamp? DiskVersion);

    private static ScriptBlockAst? ParseScript(string source, out Token[] tokens, out ParseError[] errors)
    {
        var script = PowerShellScriptParseService.ParseGuardedEditorSource(source, out tokens, out errors);
        return errors.Length == 0 && script is
        {
            UsingStatements.Count: 0, Attributes.Count: 0, ParamBlock: null,
            BeginBlock: null, ProcessBlock: null, CleanBlock: null, DynamicParamBlock: null,
            EndBlock: { Unnamed: true, Traps: null or { Count: 0 } }
        } ? script : null;
    }

    private static CommandAst? GetDirectCommand(StatementAst statement) =>
        statement is PipelineAst { PipelineElements: [CommandAst { Redirections.Count: 0 } command] } ? command : null;

    private static string? GetSiblingName(ExpandableStringExpressionAst path)
    {
        if (path is not
            {
                StringConstantType: StringConstantType.DoubleQuoted,
                NestedExpressions: [VariableExpressionAst { VariablePath.IsUnqualified: true } root]
            } || !root.VariablePath.UserPath.Equals("PSScriptRoot", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // Check the raw syntax too: no escapes, extra text before the variable,
        // provider qualifiers, or second path component may reach path handling.
        var raw = path.Extent.Text.AsSpan();
        var variable = root.Extent.Text.AsSpan();
        if (raw.Length < 2 || raw[0] != '"' || raw[^1] != '"' ||
            root.Extent.StartOffset != path.Extent.StartOffset + 1 ||
            !(variable.Equals("$PSScriptRoot", StringComparison.OrdinalIgnoreCase) ||
              variable.Equals("${PSScriptRoot}", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var suffix = raw[(variable.Length + 1)..^1];
        return SiblingName.IsMatch(suffix) ? suffix[1..].ToString() : null;
    }

    private static string? NormalizeLocalPath(string path)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path) ||
                OperatingSystem.IsWindows() && (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':'))
            {
                return null;
            }
            var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            // Don't turn an open path such as link/../Helpers.ps1 into proof
            // that it came from the workspace's actual sibling entry.
            return Paths.Equals(fullPath, Path.TrimEndingDirectorySeparator(path)) ? fullPath : null;
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool IsWithinWorkspace(string workspace, string path)
    {
        var relative = Path.GetRelativePath(workspace, path);
        return relative is not ("." or "..") && !Path.IsPathRooted(relative) &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static bool IsOrdinarySiblingPair(string callerPath, string siblingPath)
    {
        // Check ancestor metadata in order before looking at either leaf. Reject
        // links/junctions rather than resolving through them. Never read file contents.
        var directories = new Stack<string>();
        for (var parent = Path.GetDirectoryName(callerPath); parent is not null; parent = Path.GetDirectoryName(parent))
        {
            directories.Push(parent);
        }

        try
        {
            return directories.All(path =>
                       (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory) &&
                (File.GetAttributes(callerPath) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0 &&
                (File.GetAttributes(siblingPath) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}
