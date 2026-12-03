using System.Management.Automation;
using System.Management.Automation.Language;
using System.Management.Automation.Runspaces;
using System.Reflection;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class ClrMemberSuffixCompletion
{
    internal static CompletionItem[]? TryComplete(string source, int caret, Runspace runspace,
        MethodSignatureContext.ReadVariable read, Func<VariablePath, bool> hasSlot, Func<string, int, CompletionItem[]> complete,
        Func<Func<Type?>, Type, IDefinitionDiskWitness> witness, CancellationToken token)
    {
        if (source.Length > 65_536 || caret <= 1 || caret >= source.Length || !IsIdentifierPart(source[caret])) return null;
        var start = caret;
        while (start > 0 && IsIdentifierPart(source[start - 1])) start--;
        if (start < 2 || start == caret || !IsIdentifierStart(source[start]) || source[start - 1] is not ('.' or ':')) return null;

        token.ThrowIfCancellationRequested();
        if (PowerShellScriptParseService.ParseGuardedEditorSource(source, out _, out var errors) is not
            { UsingStatements.Count: 0 } script || errors.Length != 0 || script.Find(node => node is TypeDefinitionAst, true) is not null ||
            script.FindAll(node => node is MemberExpressionAst member && IsSlot(member), true).Take(2).ToArray() is not [MemberExpressionAst access])
            return null;

        var length = access.Member.Extent.EndOffset - start;
        var prefix = source[start..caret];
        var draft = DraftMethodReceiver.Find(access, errors);
        if (ReadReceiverType() is not { } type || GetTypeText(type) is not { } typeText ||
            Parser.ParseInput($"[{typeText}]", out _, out var typeErrors).Find(node => node is TypeExpressionAst, true) is not
                TypeExpressionAst { TypeName: var probeType } || typeErrors.Length != 0 || !ProbeTypeMatches()) return null;

        // Only a type and the exact member prefix go back to the SDK. The project
        // source, original receiver expression and method arguments are not in this probe.
        var head = access.Static ? $"[{typeText}]::" : $"([{typeText}]$null).";
        var rows = complete(head + prefix, head.Length + prefix.Length).Where(item =>
            item.ReplacementIndex == head.Length && item.ReplacementLength == prefix.Length &&
            item.Kind is CompletionKind.Property or CompletionKind.Method &&
            ReadName(item).StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            ReadName(item).All(IsIdentifierPart) &&
            (access is not InvokeMemberExpressionAst || item.Kind == CompletionKind.Method)).ToArray();
        if (rows.Length == 0) return null;
        var binding = witness(() => ProbeTypeMatches() ? ReadReceiverType() : null, type);
        return rows.Select(item => item with
        {
            ReplacementIndex = start,
            ReplacementLength = length,
            ToolTip = $"CLR member on {MethodSignatureContext.FormatType(type, qualified: false)}\n{item.ToolTip}",
            SourceDiskWitness = binding
        }).ToArray();

        bool IsSlot(MemberExpressionAst member)
        {
            if (member is InvokeMemberExpressionAst { GenericTypeArguments.Count: > 0 } ||
                member.Member is not StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } word ||
                word.Extent.StartOffset != start || word.Extent.EndOffset <= caret || word.Extent.Text != word.Value ||
                !word.Value.All(IsIdentifierPart)) return false;
            var end = member.Expression.Extent.EndOffset;
            var op = member.Static ? "::" : member.NullConditional ? "?." : ".";
            return end == start - op.Length && source.AsSpan(end, op.Length).SequenceEqual(op);
        }

        bool ProbeTypeMatches()
        {
            var previous = Runspace.DefaultRunspace;
            try
            {
                Runspace.DefaultRunspace = runspace;
                return MethodSignatureContext.ResolveType(probeType) == type;
            }
            catch (Exception error) when (IsUnavailableType(error)) { return false; }
            finally { Runspace.DefaultRunspace = previous; }
        }

        Type? ReadReceiverType()
        {
            var previous = Runspace.DefaultRunspace;
            try
            {
                Runspace.DefaultRunspace = runspace;
                if (draft?.DeclaredType is { } declared) return MethodSignatureContext.ResolveType(declared);
                if (MethodSignatureContext.ResolveCompletionReceiver(access.Expression, read, access.Static, source) is { } known)
                    return known;
                if (draft?.Initializer is { } initializer && DraftMethodReceiver.FindVariableReceiver(access.Expression) is { } variable &&
                    !hasSlot(variable.VariablePath)) return MethodSignatureContext.ResolveInertReceiver(initializer, source);
                return null;
            }
            catch (Exception error) when (IsUnavailableType(error)) { return null; }
            finally { Runspace.DefaultRunspace = previous; }
        }
    }

    private static string ReadName(CompletionItem item) => item.Kind == CompletionKind.Method && item.CompletionText.EndsWith('(')
        ? item.CompletionText[..^1] : item.CompletionText;

    private static string? GetTypeText(Type type, int depth = 0)
    {
        if (depth >= 6 || !type.IsVisible || type.IsNested || !MethodSignatureContext.SupportsDraftReceiver(type) ||
            typeof(PSObject).IsAssignableFrom(type) || type == typeof(PSCustomObject)) return null;
        if (type.IsArray)
            return GetTypeText(type.GetElementType()!, depth + 1) is { } element && type.GetArrayRank() <= 4
                ? element + "[" + new string(',', type.GetArrayRank() - 1) + "]" : null;

        var name = (type.IsGenericType ? type.GetGenericTypeDefinition().FullName?.Split('`', 2)[0] : type.FullName);
        if (name is not { Length: > 0 and <= 256 } ||
            !name.Split('.').All(part => part.Length > 0 && IsIdentifierStart(part[0]) && part.All(IsIdentifierPart))) return null;
        if (!type.IsGenericType) return name;
        var arguments = type.GetGenericArguments();
        if (arguments.Length > 8) return null;
        var types = arguments.Select(argument => GetTypeText(argument, depth + 1)).ToArray();
        return types.All(argument => argument is not null) ? name + "[" + string.Join(",", types) + "]" : null;
    }

    private static bool IsIdentifierStart(char value) => value is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '_';
    private static bool IsIdentifierPart(char value) => IsIdentifierStart(value) || value is >= '0' and <= '9';
    private static bool IsUnavailableType(Exception error) => error is RuntimeException or TypeLoadException or ReflectionTypeLoadException or
        FileLoadException or FileNotFoundException or NotSupportedException;
}
