using System.Management.Automation;
using System.Management.Automation.Language;
using System.Management.Automation.Runspaces;
using System.Reflection;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class DraftClrEventCompletion
{
    internal static CompletionItem[] Append(string source, int caret, CompletionItem[] native, Runspace runspace,
        MethodSignatureContext.ReadVariable read, CancellationToken cancellationToken)
    {
        if (source.Length > 131_072 || caret < 2 || caret > source.Length)
        {
            return native;
        }

        var start = caret;
        while (start > 0 && IsIdentifierCharacter(source[start - 1]))
        {
            start--;
        }
        if (start < 2 || source[start - 1] != '.')
        {
            return native;
        }

        var end = caret;
        while (end < source.Length && IsIdentifierCharacter(source[end]))
        {
            end++;
        }
        if (native.Any(item => item.ReplacementIndex != start || item.ReplacementLength != end - start ||
            item.Kind is not (CompletionKind.Method or CompletionKind.Property)) ||
            source.Contains("#requires", StringComparison.OrdinalIgnoreCase) ||
            CommandSignatureContext.MayDiscoverFromKeyword(source) ||
            CommandSignatureContext.MayProbeAssembly(source, allowUnqualifiedTypeLists: true) ||
            CommandSignatureContext.ParseWithIsolatedDynamicKeywords(source, out _, out var errors) is not { } script ||
            errors.Length > 64)
        {
            return native;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var slots = script.FindAll(node => node is MemberExpressionAst member && IsExactSlot(member), true).Take(2).ToArray();
        if (slots is not [MemberExpressionAst access])
        {
            return native;
        }

        var saved = Runspace.DefaultRunspace;
        try
        {
            Runspace.DefaultRunspace = runspace;
            var type = GetDraftType(access);
            if (type is null)
            {
                return native;
            }

            var existing = native.Select(row => row.ListItemText).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var added = new List<CompletionItem>();
            var prefix = source[start..caret];
            foreach (var item in type.GetEvents(BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy)
                         .Where(item => item.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                         .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.Name, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (CommandSignatureContext.IsBareName(item.Name) && existing.Add(item.Name))
                {
                    added.Add(new(item.Name, item.Name, $"Editor draft | .NET event\n{item.Name}\n{MethodSignatureContext.FormatType(type, qualified: false)}",
                        start, end - start, CompletionKind.Event));
                }
            }
            return added.Count == 0 ? native : [.. native, .. added];
        }
        catch (Exception error) when (error is RuntimeException or TypeLoadException or ReflectionTypeLoadException or
            System.IO.FileLoadException or System.IO.FileNotFoundException or NotSupportedException)
        {
            return native;
        }
        finally
        {
            Runspace.DefaultRunspace = saved;
        }

        Type? GetDraftType(MemberExpressionAst member)
        {
            if (errors.Any(error => error.Extent.StartOffset < member.Expression.Extent.EndOffset &&
                error.Extent.EndOffset > member.Expression.Extent.StartOffset))
            {
                return null;
            }
            if (DraftMethodReceiver.Find(member, errors) is { } draft)
            {
                if (draft.DeclaredType is { } declared && MethodSignatureContext.ResolveType(declared) is { } type &&
                    MethodSignatureContext.SupportsDraftReceiver(type))
                {
                    return type;
                }
                if (draft.Initializer is { } initializer &&
                    DraftMethodReceiver.FindVariableReceiver(member.Expression) is { } variable &&
                    (!read(variable.VariablePath, out var live) || live is null))
                {
                    return MethodSignatureContext.ResolveInertReceiver(initializer, source);
                }
            }
            return MethodSignatureContext.ResolveInertReceiver(member.Expression, source);
        }

        bool IsExactSlot(MemberExpressionAst member)
        {
            if (member.Static || member.Expression.Extent.EndOffset != start - (member.NullConditional ? 2 : 1) ||
                member.Extent.EndOffset != end || member.NullConditional && source[start - 2] != '?')
            {
                return false;
            }
            return member.Member switch
            {
                StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } name =>
                    name.Extent.StartOffset == start && name.Extent.EndOffset == end && name.Value == source[start..end],
                ErrorExpressionAst when start == end => errors.Any(error => error.ErrorId == "MissingPropertyName" &&
                    error.Extent.StartOffset == start && error.Extent.EndOffset == start),
                _ => false
            };
        }
    }

    private static bool IsIdentifierCharacter(char ch) => char.IsLetterOrDigit(ch) || ch == '_';
}
