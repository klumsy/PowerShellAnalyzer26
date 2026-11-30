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
        if ((uint)request.CaretOffset > (uint)request.Caller.Text.Length ||
            NormalizeLocalPath(request.WorkspaceRoot) is not { } workspace ||
            NormalizeLocalPath(request.Caller.SourcePath) is not { } callerPath ||
            !Path.GetExtension(callerPath).Equals(".ps1", StringComparison.OrdinalIgnoreCase) ||
            !IsWithinWorkspace(workspace, callerPath) ||
            ParseScript(request.Caller.Text, out _, out _)?.EndBlock?.Statements is not [var prologue, var use, ..] ||
            GetDirectCommand(prologue) is not { InvocationOperator: TokenKind.Dot, CommandElements: [ExpandableStringExpressionAst path] } ||
            GetSiblingName(path) is not { } sibling ||
            GetDirectCommand(use) is not { InvocationOperator: TokenKind.Unknown } command ||
            command.CommandElements[0] is not StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } name ||
            name.Value != name.Extent.Text || !CommandSignatureContext.IsCommandName(name.Value) || name.Value.Contains('\\') ||
            request.CaretOffset < name.Extent.StartOffset || request.CaretOffset > name.Extent.EndOffset)
        {
            return null;
        }

        var siblingPath = Path.Combine(Path.GetDirectoryName(callerPath)!, sibling);
        if (Paths.Equals(callerPath, siblingPath) || !IsWithinWorkspace(workspace, siblingPath))
        {
            return null;
        }

        var targets = request.OpenScripts.Where(snapshot => Paths.Equals(siblingPath, NormalizeLocalPath(snapshot.SourcePath)))
            .Take(2).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        if (targets is not [var target] || !IsOrdinarySiblingPair(callerPath, siblingPath) ||
            ParseScript(target.Text, out var tokens, out var errors) is not { EndBlock: { } body } helper)
        {
            return null;
        }

        Token? match = null;
        foreach (var statement in body.Statements)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (statement is not FunctionDefinitionAst definition ||
                CommandSignatureContext.GetFunctionNameToken(definition, tokens) is not { } token ||
                !CommandSignatureContext.IsRootDeclaration(helper, definition, token, tokens, errors, target.Text.Length))
            {
                return null;
            }

            if (definition.Name.Equals(name.Value, StringComparison.OrdinalIgnoreCase))
            {
                if (match is not null)
                {
                    return null;
                }
                match = token;
            }
        }

        return match is null ? null : new DotSourcedDefinitionLocation(target, match.Text, match.Extent.StartOffset);
    }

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
