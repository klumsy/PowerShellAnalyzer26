using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class LiveModuleQualifierCompletion
{
    public static CompletionItem[] CompleteIfMissing(
        string source,
        int caret,
        CompletionItem[] baseline,
        Func<IEnumerable<PSModuleInfo>> readLoadedModules,
        CancellationToken cancellationToken)
    {
        if (baseline.Length != 0 || source.Length > 32_768 || caret <= 0 || caret >= source.Length ||
            !IsModuleNameCharacter(source[caret - 1]))
        {
            return baseline;
        }

        var separator = caret;
        while (separator < source.Length && IsModuleNameCharacter(source[separator]))
        {
            separator++;
        }

        if (separator + 1 >= source.Length || source[separator] != '\\')
        {
            return baseline;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var script = PowerShellScriptParseService.ParseGuardedEditorSource(source, out _, out var errors);
        if (script is null || errors.Length != 0 ||
            script.Find(node =>
                node is StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } literal &&
                literal.Parent is CommandAst command &&
                command.InvocationOperator is TokenKind.Unknown or TokenKind.Ampersand &&
                ReferenceEquals(literal, command.CommandElements[0]) &&
                literal.Extent.StartOffset < caret && separator < literal.Extent.EndOffset &&
                literal.Value == literal.Extent.Text,
                searchNestedScriptBlocks: true) is not StringConstantExpressionAst target)
        {
            return baseline;
        }

        var start = target.Extent.StartOffset;
        var currentModule = source[start..separator];
        var commandName = source[(separator + 1)..target.Extent.EndOffset];
        if (!IsSimpleModuleName(currentModule) || !CommandSignatureContext.IsBareName(commandName))
        {
            return baseline;
        }

        var prefix = source[start..caret];
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var module in readLoadedModules())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (module.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                IsSimpleModuleName(module.Name) &&
                module.ExportedCommands.TryGetValue(commandName, out var export) &&
                export.Visibility == SessionStateEntryVisibility.Public)
            {
                if (module.Name.Equals(currentModule, StringComparison.OrdinalIgnoreCase))
                {
                    return baseline;
                }

                names.Add(module.Name);
            }
        }

        return names.Select(name => new CompletionItem(
            name, name, $"Loaded module exporting {commandName}", start, separator - start, CompletionKind.Command)).ToArray();
    }

    private static bool IsSimpleModuleName(string name) =>
        name.Length > 0 && (char.IsAsciiLetterOrDigit(name[0]) || name[0] == '_') &&
        name.All(IsModuleNameCharacter);

    private static bool IsModuleNameCharacter(char ch) => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '.';
}
