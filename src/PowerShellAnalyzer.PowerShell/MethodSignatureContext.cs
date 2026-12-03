using System.Globalization;
using System.Management.Automation;
using System.Management.Automation.Language;
using System.Reflection;
using System.Text.RegularExpressions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal sealed record MethodSignatureContext(InvokeMemberExpressionAst Call, string Name, int OpenEnd, int ArgumentIndex,
    string SourceText, Type?[] LiteralArgumentTypes, DraftMethodReceiver? DraftReceiver)
{
    private const int MaxLiteralArguments = 64;
    private static readonly Regex InstanceCall = new(
        @"\.\s*(?:\$?[\p{L}_][\p{L}\p{Nd}_]*|['""][^\r\n]*?['""])\s*[\[(]",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal delegate bool ReadVariable(VariablePath path, out object? value);

    internal static bool MayContainInvocation(string source) => source.Contains('(') &&
        (source.Contains("::", StringComparison.Ordinal) || InstanceCall.IsMatch(source));

    internal static MethodSignatureContext? Find(string source, int caret, ScriptBlockAst ast, Token[] tokens, ParseError[] errors,
        bool includeDraft)
    {
        if (source.Length > 131_072 || !source.Contains('(') ||
            (!source.Contains('.') && !source.Contains("::", StringComparison.Ordinal)) ||
            source.Contains("#requires", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        foreach (var call in ast.FindAll(node => node is InvokeMemberExpressionAst && node.Extent.StartOffset < caret, true)
                     .Cast<InvokeMemberExpressionAst>().OrderByDescending(node => node.Member.Extent.StartOffset))
        {
            if (call.Member.Extent.EndOffset >= caret ||
                (caret > call.Extent.EndOffset && !source.AsSpan(call.Extent.EndOffset, caret - call.Extent.EndOffset).IsWhiteSpace()))
            {
                continue;
            }

            var nameEnd = call.GenericTypeArguments is { Count: > 0 } generic ? generic[^1].Extent.EndOffset : call.Member.Extent.EndOffset;
            var callTokens = SignatureTokenStream.At(tokens, call.Member.Extent.StartOffset);
            var openIndex = FindOpener(callTokens, nameEnd, Math.Min(caret, call.Extent.EndOffset));
            if (openIndex >= 0 && CountArgument(callTokens, openIndex, caret) is int index)
            {
                // A dynamic member is still a real invocation, but never evaluate its name to recover metadata.
                var name = (call.Member as StringConstantExpressionAst)?.Value ?? string.Empty;
                var literals = errors.Length > MaxLiteralArguments ? [] :
                    call.Arguments?.Take(Math.Min(index + 1, MaxLiteralArguments)).Select(argument =>
                        argument.Extent.EndOffset <= caret && !errors.Any(error =>
                            error.Extent.StartOffset < argument.Extent.EndOffset &&
                            error.Extent.EndOffset > argument.Extent.StartOffset && !IsContainerRecovery(error, call))
                            ? GetLiteralType(argument) : null).ToArray() ?? [];
                var draft = includeDraft && name.Length > 0 ? DraftMethodReceiver.Find(call, errors) : null;
                return new(call, name, callTokens[openIndex].Extent.EndOffset, index, source, literals, draft);
            }
        }

        return null;
    }

    private static bool IsContainerRecovery(ParseError error, InvokeMemberExpressionAst call) =>
        error.ErrorId is "TerminatorExpectedAtEndOfString" or "IncompleteDollarSubexpressionReference" &&
        error.Extent.StartOffset < call.Extent.StartOffset && call.Extent.EndOffset <= error.Extent.EndOffset;

    internal static Type? GetLiteralType(ExpressionAst expression)
    {
        for (var depth = 0; depth < 16 && expression is ParenExpressionAst
            { Pipeline: PipelineAst { PipelineElements: [CommandExpressionAst { Redirections.Count: 0 } inner] } }; depth++)
        {
            expression = inner.Expression;
        }

        return expression switch
        {
            StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } => null,
            ConstantExpressionAst { Value: { } literal } => literal.GetType(),
            ExpandableStringExpressionAst { NestedExpressions.Count: 0 } => typeof(string),
            VariableExpressionAst { Splatted: false, VariablePath: { IsUnqualified: true } path } when
                path.UserPath.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                path.UserPath.Equals("false", StringComparison.OrdinalIgnoreCase) => typeof(bool),
            _ => null
        };
    }

    private static int FindOpener(IReadOnlyList<Token> tokens, int afterName, int limit)
    {
        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token.Extent.StartOffset >= limit) break;
            if (token.Kind == TokenKind.LParen && token.Extent.StartOffset >= afterName && token.Extent.EndOffset <= limit)
                return index;
        }
        return -1;
    }

    private static int? CountArgument(IReadOnlyList<Token> tokens, int openIndex, int caret)
    {
        var pairs = new Stack<TokenKind>();
        var argument = 0;
        for (var index = openIndex + 1; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token.Extent.EndOffset > caret || token.Kind == TokenKind.EndOfInput)
            {
                break;
            }

            switch (token.Kind)
            {
                case TokenKind.LParen or TokenKind.AtParen or TokenKind.DollarParen:
                    pairs.Push(TokenKind.RParen);
                    break;
                case TokenKind.LCurly or TokenKind.AtCurly:
                    pairs.Push(TokenKind.RCurly);
                    break;
                case TokenKind.LBracket or TokenKind.QuestionLBracket:
                    pairs.Push(TokenKind.RBracket);
                    break;
                case TokenKind.RParen or TokenKind.RCurly or TokenKind.RBracket:
                    if (!pairs.TryPop(out var expected) || expected != token.Kind)
                    {
                        return null;
                    }
                    break;
                case TokenKind.Comma when pairs.Count == 0:
                    argument++;
                    break;
            }
        }

        return argument;
    }

    internal CommandSignatureHelp? Project(ReadVariable read, CommandSignatureSource source) => Project(read, source, out _);

    internal CommandSignatureHelp? Project(ReadVariable read, CommandSignatureSource source, out bool hasReceiver)
    {
        var candidate = Name.Length == 0 ? null : SelectReceiver(read, ref source);
        hasReceiver = candidate is not null;
        if (candidate is not { } receiver || receiver.Type.GetType() != typeof(string).GetType())
        {
            return null;
        }

        var type = receiver.Type;
        var intrinsic = !Call.Static && Call.GenericTypeArguments is not { Count: > 0 } &&
            PowerShellCollectionSignatures.SupportsReceiver(type, receiver.StoredValue)
            ? PowerShellCollectionSignatures.CanonicalName(Name) : null;
        PSMemberInfo? collectionMember = null;
        if (intrinsic is not null &&
            (!PowerShellCollectionSignatures.TryReadMember(type, receiver.StoredValue, intrinsic, out collectionMember) ||
                collectionMember is not null and not PSMethod))
        {
            return null;
        }

        var isConstructor = Call.Static && Name.Equals("new", StringComparison.OrdinalIgnoreCase);
        const BindingFlags shared = BindingFlags.Public | BindingFlags.FlattenHierarchy;
        IEnumerable<MethodBase> members = isConstructor ? type.GetConstructors(shared | BindingFlags.Instance)
            : type.GetMethods(shared | (Call.Static ? BindingFlags.Static : BindingFlags.Instance))
                .Where(method => !method.IsSpecialName && method.Name.Equals(Name, StringComparison.OrdinalIgnoreCase));
        var canonicalName = Name;
        var signatures = new List<CommandSignatureSet>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var selected = 0;
        (int MissingCapacity, int NegativeMatches, int NegativeExact, int Arity)? bestScore = null;
        var argumentCount = Math.Max(ArgumentIndex + 1, Call.Arguments?.Count ?? 0);
        var typeArguments = Call.GenericTypeArguments is { Count: > 0 } generic
            ? generic.Select(ResolveType).ToArray() : null;
        if (typeArguments?.Any(argument => argument is null) == true)
        {
            return null;
        }

        foreach (var original in members)
        {
            var member = original;
            if (typeArguments is not null)
            {
                if (member is not MethodInfo { IsGenericMethodDefinition: true } definition ||
                    definition.GetGenericArguments().Length != typeArguments.Length)
                {
                    continue;
                }
                try
                {
                    member = definition.MakeGenericMethod(typeArguments!);
                }
                catch (ArgumentException)
                {
                    continue; // This overload does not accept the supplied type arguments.
                }
            }

            var metadata = member.GetParameters();
            var variadic = metadata.Length > 0 && metadata[^1].CustomAttributes.Any(attribute =>
                attribute.AttributeType == typeof(ParamArrayAttribute) ||
                attribute.AttributeType.FullName == "System.Runtime.CompilerServices.ParamCollectionAttribute");
            var active = ArgumentIndex < metadata.Length ? ArgumentIndex : variadic ? metadata.Length - 1 : -1;
            var parameters = metadata.Select((parameter, index) => new CommandSignatureParameter(
                parameter.Name ?? "arg" + (index + 1).ToString(CultureInfo.InvariantCulture),
                FormatType(parameter.ParameterType), !parameter.IsOptional && (!variadic || index != metadata.Length - 1),
                index, TakesPipelineInput: false)).ToArray();
            canonicalName = isConstructor ? "new" : member.Name;
            var suffix = member is MethodInfo { IsGenericMethod: true } method
                ? $"[{string.Join(", ", method.GetGenericArguments().Select(FormatType))}]" : string.Empty;
            var prefix = member is MethodInfo callable
                ? (Call.Static ? "static " : string.Empty) + FormatType(callable.ReturnType) : FormatType(type);
            var arguments = parameters.Select((parameter, index) =>
                (variadic && index == parameters.Length - 1 ? "params " : string.Empty) +
                parameter.TypeName + " " + parameter.Name + (metadata[index].IsOptional ? " = ..." : string.Empty));
            var syntax = $"{prefix} {canonicalName}{suffix}({string.Join(", ", arguments)})";
            if (!seen.Add(syntax))
            {
                continue;
            }

            var score = RankOverload(metadata, variadic, argumentCount);
            if (bestScore is null || score.CompareTo(bestScore.Value) < 0)
            {
                selected = signatures.Count;
                bestScore = score;
            }
            signatures.Add(new(syntax, syntax, false, active < 0 ? null : parameters[active].Name, parameters));
            if (signatures.Count == 100)
            {
                break;
            }
        }

        if (signatures.Count == 0)
        {
            return intrinsic is not null && collectionMember is null
                ? PowerShellCollectionSignatures.Project(this, intrinsic, FormatType(type), source)
                : null;
        }

        return new CommandSignatureHelp(canonicalName, Name, FormatType(type), signatures, selected, source)
        {
            IsDotNetMethod = true,
            InvocationStartOffset = Call.Expression.Extent.StartOffset,
            InvocationNameEndOffset = OpenEnd
        };
    }

    private Receiver? SelectReceiver(ReadVariable read, ref CommandSignatureSource source)
    {
        if (DraftReceiver?.DeclaredType is { } declared && ResolveType(declared) is { } type && SupportsDraftReceiver(type))
        {
            source = CommandSignatureSource.EditorDraft;
            return new(type);
        }

        if (ResolveReceiver(Call.Expression, read, Call.Static, SourceText) is { } live)
        {
            return live;
        }

        if (DraftReceiver?.Initializer is { } initializer && ResolveInertReceiver(initializer, SourceText) is { } draft)
        {
            source = CommandSignatureSource.EditorDraft;
            return new(draft);
        }

        return null;
    }

    internal static Type? ResolveInertReceiver(ExpressionAst expression, string source) =>
        ResolveReceiver(expression, IgnoreVariables, false, source) is { } receiver && SupportsDraftReceiver(receiver.Type)
            ? receiver.Type : null;

    internal static Type? ResolveCompletionReceiver(ExpressionAst expression, ReadVariable read, bool isStatic, string source) =>
        ResolveReceiver(expression, read, isStatic, source)?.Type;

    private static bool IgnoreVariables(VariablePath _, out object? value)
    {
        value = null;
        return false;
    }

    internal static bool SupportsDraftReceiver(Type type) => type.GetType() == typeof(string).GetType() &&
        type != typeof(void) && !type.IsByRef && !type.IsByRefLike && !type.IsPointer && !type.ContainsGenericParameters &&
        Nullable.GetUnderlyingType(type) is null;

    private (int MissingCapacity, int NegativeMatches, int NegativeExact, int Arity) RankOverload(
        ParameterInfo[] parameters, bool variadic, int argumentCount)
    {
        var matches = 0;
        var exact = 0;
        for (var index = 0; index < LiteralArgumentTypes.Length; index++)
        {
            if (LiteralArgumentTypes[index] is not { } literal || index >= parameters.Length && !variadic)
            {
                continue;
            }
            var slot = Math.Min(index, parameters.Length - 1);
            var parameter = parameters[slot].ParameterType;
            var element = variadic && slot == parameters.Length - 1 && parameter.IsSZArray ? parameter.GetElementType() : null;
            if (parameter.IsByRef || parameter.ContainsGenericParameters)
            {
                continue;
            }
            // A params array can take an array in its declared slot or elements in the expanded form.
            // This is a display hint; do not guess at PowerShell conversions or bind the invocation.
            if ((index == slot && parameter == literal) || element == literal)
            {
                exact++;
                matches++;
            }
            else if ((index == slot && parameter.IsAssignableFrom(literal)) || element?.IsAssignableFrom(literal) == true)
            {
                matches++;
            }
        }

        return (parameters.Length < argumentCount && !variadic ? 1 : 0, -matches, -exact,
            parameters.Length >= argumentCount ? parameters.Length - argumentCount
                : variadic ? 100 : 200 + argumentCount - parameters.Length);
    }

    private readonly record struct Receiver(Type Type, object? StoredValue = null);

    private static Receiver? ResolveReceiver(ExpressionAst expression, ReadVariable read, bool isStatic, string source, int depth = 0)
    {
        if (depth == 16)
        {
            return null;
        }
        if (isStatic)
        {
            return expression is TypeExpressionAst type && ResolveType(type.TypeName) is { } resolved ? new(resolved) : null;
        }

        return expression switch
        {
            ParenExpressionAst
            {
                Pipeline: PipelineAst { PipelineElements: [CommandExpressionAst { Redirections.Count: 0 } inner] }
            } => ResolveReceiver(inner.Expression, read, false, source, depth + 1),
            ConvertExpressionAst cast when ResolveType(cast.Type.TypeName) is { } target => new(target),
            ConstantExpressionAst { Value: { } literal } => new(literal.GetType()),
            ExpandableStringExpressionAst { NestedExpressions.Count: 0 } => new(typeof(string)),
            ArrayLiteralAst or ArrayExpressionAst or UnaryExpressionAst { TokenKind: TokenKind.Comma } => new(typeof(object[])),
            BinaryExpressionAst { Operator: TokenKind.DotDot, Left: ConstantExpressionAst, Right: ConstantExpressionAst } =>
                new(typeof(object[])),
            VariableExpressionAst { Splatted: false } variable when read(variable.VariablePath, out var value) => FromStored(value),
            InvokeMemberExpressionAst constructor => ResolveConstructorReceiver(constructor),
            IndexExpressionAst or MemberExpressionAst => ResolveStoredReceiver(source, expression, read),
            _ => null
        };
    }

    private static Receiver? ResolveConstructorReceiver(InvokeMemberExpressionAst constructor)
    {
        if (constructor is not
            {
                Static: true, GenericTypeArguments: null or { Count: 0 }, Expression: TypeExpressionAst type,
                Member: StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } name
            } || !name.Extent.Text.Equals("new", StringComparison.OrdinalIgnoreCase) ||
            !constructor.Extent.Text.EndsWith(')') ||
            ResolveType(type.TypeName) is not
                { IsAbstract: false, IsInterface: false, ContainsGenericParameters: false, IsByRefLike: false } resolved ||
            resolved.GetType() != typeof(string).GetType() || resolved == typeof(void) ||
            Nullable.GetUnderlyingType(resolved) is not null || typeof(PSObject).IsAssignableFrom(resolved))
        {
            return null;
        }

        // A constructor has an explicit result type. Do not invoke it or bind/evaluate its arguments.
        return resolved.IsValueType || resolved.GetConstructors().Length > 0 ? new(resolved) : null;
    }

    private static Receiver? ResolveStoredReceiver(string source, ExpressionAst expression, ReadVariable read)
    {
        if (PausedEditorMemberSlice.TryReadLocalReceiver(source, expression) is not { Accesses.Length: > 0 and <= 16 } path ||
            !read(new VariablePath(path.Name), out var value))
        {
            return null;
        }
        foreach (var access in path.Accesses)
        {
            if (!access.TryRead(value, out value))
            {
                return null;
            }
        }
        return FromStored(value);
    }

    private static Receiver? FromStored(object? value) =>
        (value is PSObject wrapper ? wrapper.BaseObject : value) is { } raw ? new(raw.GetType(), value) : null;

    internal static Type? ResolveType(ITypeName name) => SignatureMetadataSafety.IsUnqualifiedType(name) ? name.GetReflectionType() : null;

    private static string FormatType(Type type) => FormatType(type, qualified: true);

    internal static string FormatType(Type type, bool qualified)
    {
        if (type.IsByRef) return "[ref] " + FormatType(type.GetElementType()!, qualified);
        if (type.IsArray) return FormatType(type.GetElementType()!, qualified) + "[" + new string(',', type.GetArrayRank() - 1) + "]";
        if (type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition();
            var name = (qualified ? definition.FullName : null) ?? definition.Name;
            return name.Split('`', 2)[0] + "[" + string.Join(", ", type.GetGenericArguments().Select(argument => FormatType(argument, qualified))) + "]";
        }

        if (type == typeof(string)) return "string";
        if (type == typeof(object)) return "object";
        if (type == typeof(int)) return "int";
        if (type == typeof(long)) return "long";
        if (type == typeof(bool)) return "bool";
        if (type == typeof(double)) return "double";
        if (type == typeof(char)) return "char";
        if (type == typeof(void)) return "void";
        return (qualified ? type.FullName : null) ?? type.Name;
    }
}
