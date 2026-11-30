using System.Management.Automation;
using System.Management.Automation.Language;
using System.Management.Automation.Runspaces;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public Task<AliasExpansion?> GetAliasExpansionAsync(
        string scriptText, int caretOffset, CancellationToken cancellationToken = default) =>
        Task.Run(() => GetAliasExpansion(scriptText, caretOffset, cancellationToken), cancellationToken);

    private AliasExpansion? GetAliasExpansion(string scriptText, int caretOffset, CancellationToken cancellationToken)
    {
        var token = FindBareCommandAtCaret(scriptText, caretOffset);
        // Allow a short handoff from prompt/provider refresh, not a wait behind execution.
        if (token is null || !_executionGate.Wait(TimeSpan.FromMilliseconds(100), cancellationToken))
        {
            return null;
        }

        string? target;
        try
        {
            lock (_pipelineSync)
            {
                if (_disposed)
                {
                    return null;
                }
            }

            if (_runspace.RunspaceAvailability != RunspaceAvailability.Available)
            {
                return null;
            }

            // Exact SDK discovery does not run a pipeline, import modules, or call lookup hooks.
            var commands = _runspace.SessionStateProxy.InvokeCommand;
            var alias = commands.GetCommands(token.Value, CommandTypes.Alias, nameIsPattern: false)
                .OfType<AliasInfo>()
                .FirstOrDefault();
            target = alias is null ? null : ResolveBareAliasTarget(alias, cancellationToken);
        }
        finally
        {
            _executionGate.Release();
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (target is null)
        {
            return null;
        }

        var start = token.Extent.StartOffset;
        var end = token.Extent.EndOffset;
        var rewritten = string.Concat(scriptText.AsSpan(0, start), target, scriptText.AsSpan(end));
        // Even a bare name could be parsed as a keyword in this position.
        var replacement = FindBareCommandAtCaret(rewritten, start);
        return replacement?.Extent.StartOffset == start && replacement.Extent.EndOffset == start + target.Length
            ? new AliasExpansion(start, end - start, target)
            : null;
    }

    private static string? ResolveBareAliasTarget(AliasInfo alias, CancellationToken cancellationToken)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (alias.Visibility == SessionStateEntryVisibility.Public &&
               visited.Add(alias.Name) && IsBareName(alias.Definition))
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Follow PowerShell's own alias binding, but reject qualified/path targets and
            // implicit-name fallbacks that cannot safely be emitted as bare source text.
            if (alias.ReferencedCommand is not { Visibility: SessionStateEntryVisibility.Public } command ||
                !string.Equals(command.Name, alias.Definition, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (command is not AliasInfo next)
            {
                return command.CommandType is CommandTypes.Cmdlet or CommandTypes.Function or CommandTypes.Filter
                    ? command.Name
                    : null;
            }

            alias = next;
        }

        return null;
    }

    private static StringConstantExpressionAst? FindBareCommandAtCaret(string scriptText, int caretOffset)
    {
        if ((uint)caretOffset > (uint)scriptText.Length)
        {
            return null;
        }

        var script = Parser.ParseInput(scriptText, out _, out var errors);
        if (errors.Length != 0)
        {
            return null;
        }

        var command = script.Find(node =>
            node is CommandAst { InvocationOperator: TokenKind.Unknown } candidate &&
            candidate.CommandElements[0] is StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } name &&
            name.Extent.StartOffset <= caretOffset && caretOffset <= name.Extent.EndOffset &&
            IsBareName(name.Extent.Text) &&
            IsTopLevelPipeline(candidate, script), searchNestedScriptBlocks: false) as CommandAst;
        return (StringConstantExpressionAst?)command?.CommandElements[0];
    }

    private static bool IsTopLevelPipeline(CommandAst command, ScriptBlockAst script)
    {
        if (command.Parent is not PipelineAst pipeline)
        {
            return false;
        }

        var parent = pipeline.Parent;
        while (parent is PipelineChainAst)
        {
            parent = parent.Parent;
        }

        return parent is NamedBlockAst && ReferenceEquals(parent.Parent, script);
    }

    private static bool IsBareName(string name) =>
        name is "?" or "%" ||
        (name.Length > 0 && (char.IsAsciiLetter(name[0]) || name[0] == '_') &&
         name.All(static ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-'));
}
