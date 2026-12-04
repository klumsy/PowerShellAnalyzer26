using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class SourceTypeDefinitionResolver
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private const int MaxLineage = 8;

    internal sealed record Document(ScriptBlockAst Script, Token[] Tokens, ParseError[] Errors);
    internal sealed record Use(string? TypeName, MemberExpressionAst? Member, VariablePath? UnboundReceiver = null);
    internal sealed record Site(Use Reference, IScriptExtent Extent);
    internal sealed record Symbol(SourceTypeDefinitionLocation Location, IScriptExtent Extent);
    internal sealed record Declaration(TypeDefinitionAst Ast, Token[] Tokens, WorkspaceModuleTypeCompletion.SourceType? Imported);

    internal static Document? ReadDocument(string source)
    {
        if (source.Length is 0 or > 131_072 || (!source.Contains('[') && !source.Contains('.') &&
                !source.Contains("class", StringComparison.OrdinalIgnoreCase) && !source.Contains("enum", StringComparison.OrdinalIgnoreCase)) ||
            PowerShellScriptParseService.ParseGuardedEditorSource(source, out var tokens, out var errors) is not { } script ||
            errors.Length > 64)
            return null;
        return new(script, tokens, errors);
    }

    internal static IEnumerable<Site> ReadSites(Document source, CancellationToken token, int? caret = null,
        string? name = null, bool membersOnly = false)
    {
        foreach (var ast in source.Script.FindAll(node =>
            (caret is null || Contains(node.Extent, caret.Value)) && node is TypeExpressionAst or TypeConstraintAst or MemberExpressionAst,
            searchNestedScriptBlocks: true))
        {
            token.ThrowIfCancellationRequested();
            var type = ast switch { TypeExpressionAst value => value.TypeName, TypeConstraintAst constraint => constraint.TypeName, _ => null };
            if (!membersOnly && type is not null)
                foreach (var part in ReadTypeParts(type, 0).Where(part => caret is null || Contains(part.Extent, caret.Value)))
                {
                    var simple = WorkspaceModuleMethodSignature.SimpleName(part);
                    if (name is null || Names.Equals(simple, name)) yield return new(new(simple, null), part.Extent);
                }
            if (ast is not MemberExpressionAst { Member: StringConstantExpressionAst word } member ||
                caret is not null && !Contains(word.Extent, caret.Value) || name is not null && !Names.Equals(word.Value, name))
                continue;
            if (word.StringConstantType != StringConstantType.BareWord || word.Value != word.Extent.Text ||
                !CommandSignatureContext.IsBareName(word.Value) || HasError(source.Errors, word.Extent))
                yield return new(new(null, member), word.Extent);
            else yield return new(ReadReceiver(member, source.Errors), word.Extent);
        }
    }

    internal static Dictionary<string, Declaration>? Bind(Document source, WorkspaceModuleTypeCompletion.Imports? imports,
        CancellationToken token)
    {
        if (source.Script.EndBlock is not { Unnamed: true } body) return null;
        var types = new Dictionary<string, Declaration>(Names);
        var ambiguous = source.Script.FindAll(node => node is TypeDefinitionAst, searchNestedScriptBlocks: true)
            .Cast<TypeDefinitionAst>().GroupBy(type => type.Name, Names)
            .Where(group => group.Skip(1).Any() || !ReferenceEquals(group.First().Parent, body))
            .Select(group => group.Key).ToHashSet(Names);
        foreach (var type in body.Statements.OfType<TypeDefinitionAst>())
        {
            token.ThrowIfCancellationRequested();
            if (ambiguous.Contains(type.Name) || HasError(source.Errors, type.Extent)) continue;
            if (!types.TryAdd(type.Name, new(type, source.Tokens, null))) return null;
        }
        if (imports is not null)
            foreach (var (importedName, imported) in imports.Types)
                if (!types.TryAdd(importedName, new(imported.Declaration, imported.Tokens, imported))) return null;
        return types;
    }

    internal static Symbol? Resolve(Document source, Use use, Dictionary<string, Declaration> types, CancellationToken token)
    {
        if (use.TypeName is not { } name || !types.TryGetValue(name, out var owner)) return null;
        if (use.Member is { } access)
        {
            if (FindMember(owner, access, types, source.Errors, token) is not { } member) return null;
            return MakeSymbol(member.Owner, member.Label, member.Token);
        }
        var declaration = FindTypeToken(owner);
        return declaration is null ? null : MakeSymbol(owner, owner.Ast.Name, declaration);
    }

    internal static Symbol? DeclarationAt(Dictionary<string, Declaration> types, int caret)
    {
        foreach (var type in types.Values.Where(type => type.Imported is null && Contains(type.Ast.Extent, caret)))
        {
            if (FindTypeToken(type) is { } declaration && Contains(declaration.Extent, caret))
                return MakeSymbol(type, type.Ast.Name, declaration);
            foreach (var member in type.Ast.Members.Where(member => Contains(member.Extent, caret)))
            {
                if (member is FunctionMemberAst method && FindMethodToken(type, method) is { } methodName && Contains(methodName.Extent, caret))
                    return MakeSymbol(type, type.Ast.Name + "." + (method.IsConstructor ? "new" : method.Name), methodName);
                if (member is PropertyMemberAst property && FindPropertyToken(type, property) is { } propertyName && Contains(propertyName.Extent, caret))
                    return MakeSymbol(type, type.Ast.Name + "." + property.Name, propertyName);
            }
        }
        return null;
    }

    private static Symbol MakeSymbol(Declaration owner, string name, Token token) =>
        new(new(name, token.Extent.StartOffset, owner.Imported?.Source, owner.Imported?.FromDraft ?? false, owner.Imported?.Module, null), token.Extent);

    private static IEnumerable<ITypeName> ReadTypeParts(ITypeName type, int depth)
    {
        if (depth >= 8) return [];
        return type switch
        {
            TypeName => [type],
            ArrayTypeName array => ReadTypeParts(array.ElementType, depth + 1),
            GenericTypeName generic => generic.GenericArguments.Prepend(generic.TypeName)
                .SelectMany(argument => ReadTypeParts(argument, depth + 1)),
            _ => []
        };
    }

    private static bool Contains(IScriptExtent extent, int offset) => extent.StartOffset <= offset && offset <= extent.EndOffset;

    private static Use ReadReceiver(MemberExpressionAst member, ParseError[] errors)
    {
        if (member.Static)
            return new(WorkspaceModuleMethodSignature.SimpleName((member.Expression as TypeExpressionAst)?.TypeName), member);
        if (WorkspaceModuleMethodSignature.FindExpressionType(member.Expression) is { } inline)
            return new(inline, member);
        if (DraftMethodReceiver.FindVariableReceiver(member.Expression) is not { VariablePath.IsUnqualified: true } variable ||
            DraftMethodReceiver.FindBody(member, allowTypeMember: true) is not { } scope)
            return new(null, member);
        if (Names.Equals(variable.VariablePath.UserPath, "this"))
        {
            if (scope.Function?.Parent is not FunctionMemberAst { IsStatic: false, Parent: TypeDefinitionAst owner } ||
                !scope.Block.Statements.Take(scope.Index).All(statement => IsPassiveSetup(statement, variable.VariablePath)))
                return new(null, member);
            return new(owner.Name, member);
        }

        var draft = DraftMethodReceiver.FindAt(member, member.Expression, errors, allowTypeMember: true);
        if (WorkspaceModuleMethodSignature.SimpleName(draft?.DeclaredType) is { } declared)
            return new(declared, member);
        if (draft?.Initializer is not { } initializer || WorkspaceModuleMethodSignature.FindExpressionType(initializer) is not { } name ||
            !scope.Block.Statements.Take(scope.Index - 1).All(statement => IsPassiveSetup(statement, variable.VariablePath)) ||
            (scope.Scope.ParamBlock?.Parameters ?? scope.Function?.Parameters)?.Any(parameter =>
                SameVariable(parameter.Name.VariablePath, variable.VariablePath)) == true)
            return new(null, member);
        return new(name, member, variable.VariablePath);
    }

    private static bool IsPassiveSetup(StatementAst statement, VariablePath receiver) => statement is TypeDefinitionAst or FunctionDefinitionAst ||
        WorkspaceModuleExports.IsLiteralInitializer(statement) &&
        statement is AssignmentStatementAst { Left: VariableExpressionAst variable } && !SameVariable(variable.VariablePath, receiver);

    private static bool SameVariable(VariablePath first, VariablePath second) =>
        first.UserPath.AsSpan((first.UserPath.LastIndexOf(':') + 1)..).Equals(second.UserPath, StringComparison.OrdinalIgnoreCase);

    private static (Declaration Owner, string Label, Token Token)? FindMember(Declaration type, MemberExpressionAst access,
        Dictionary<string, Declaration> types, ParseError[] errors, CancellationToken token)
    {
        if (access.Member is not StringConstantExpressionAst word) return null;
        var call = access as InvokeMemberExpressionAst;
        var constructor = access.Static && call is not null && Names.Equals(word.Value, "new");
        var signatures = new HashSet<string>(Names);
        var candidates = new List<(Declaration Owner, FunctionMemberAst Method)>();
        if (call is not null && (call.GenericTypeArguments is { Count: > 0 } || !call.Extent.Text.EndsWith(')') ||
            HasError(errors, call.Extent) || call.Arguments is { Count: > 64 })) return null;
        var seen = new HashSet<string>(Names);
        for (Declaration? owner = type; owner is not null;)
        {
            token.ThrowIfCancellationRequested();
            if (seen.Count == MaxLineage || !seen.Add(owner.Ast.Name) || owner.Ast.Members.Count > 256) return null;
            if (call is null)
            {
                var matches = owner.Ast.Members.OfType<PropertyMemberAst>().Where(property =>
                    (owner.Ast.IsEnum ? access.Static : property.IsStatic == access.Static) &&
                    Names.Equals(property.Name, word.Value)).Take(2).ToArray();
                if (matches.Length != 0)
                    return matches is [var property] && FindPropertyToken(owner, property) is { } propertyName
                        ? (owner, owner.Ast.Name + "." + property.Name, propertyName) : null;
            }
            else
            {
                var methods = owner.Ast.Members.OfType<FunctionMemberAst>().Where(method =>
                    constructor ? method.IsConstructor && !method.IsStatic :
                    !method.IsConstructor && method.IsStatic == access.Static && Names.Equals(method.Name, word.Value)).ToArray();
                if (constructor && methods.Length == 0 && (call.Arguments?.Count ?? 0) == 0 && FindTypeToken(owner) is { } implicitCtor)
                    return (owner, owner.Ast.Name, implicitCtor);
                foreach (var method in methods.Where(method => method.Parameters.Count == (call.Arguments?.Count ?? 0)))
                {
                    var signature = string.Join("|", method.Parameters.Select(ParameterType));
                    if (signatures.Add(signature)) candidates.Add((owner, method));
                }
                if (constructor) break;
            }

            if (owner.Ast.BaseTypes.Count == 0) break;
            var parent = WorkspaceModuleMethodSignature.SimpleName(owner.Ast.BaseTypes[0].TypeName);
            if (parent is null || !types.TryGetValue(parent, out var ancestor) || !ancestor.Ast.IsClass ||
                owner.Imported is { } module && ancestor.Imported?.Source.SourcePath != module.Source.SourcePath)
                return null;
            owner = ancestor;
        }

        if (candidates.Count > 1 && call?.Arguments is { Count: > 0 } arguments)
        {
            // Exact primitive literals can disambiguate overloads. A conversion
            // or a dynamic argument remains a choice for PowerShell at execution.
            var literals = arguments.Select(MethodSignatureContext.GetLiteralType).ToArray();
            if (literals.All(literal => literal is not null))
                candidates.RemoveAll(candidate => !candidate.Method.Parameters.Select(ParameterType)
                    .Select((parameter, index) => IsExactLiteralType(parameter, literals[index]!, types)).All(exact => exact));
        }
        return candidates is [var selected] && FindMethodToken(selected.Owner, selected.Method) is { } methodName
            ? (selected.Owner, selected.Owner.Ast.Name + "." + (constructor ? "new" : selected.Method.Name), methodName) : null;
    }

    private static string ParameterType(ParameterAst parameter) =>
        parameter.Attributes.OfType<TypeConstraintAst>().FirstOrDefault()?.TypeName.FullName ?? "object";

    private static bool IsExactLiteralType(string parameter, Type literal, Dictionary<string, Declaration> types) =>
        !types.ContainsKey(parameter) &&
        (Names.Equals(parameter, literal.FullName) ||
         Names.Equals(parameter, MethodSignatureContext.FormatType(literal, qualified: true)));

    private static Token? FindTypeToken(Declaration type)
    {
        var keyword = Array.FindIndex(type.Tokens, token => Within(token, type.Ast.Extent) &&
            token.Kind == (type.Ast.IsEnum ? TokenKind.Enum : TokenKind.Class));
        return keyword >= 0 && NextToken(type.Tokens, keyword) is { } name && Names.Equals(name.Text, type.Ast.Name) ? name : null;
    }

    private static Token? FindPropertyToken(Declaration owner, PropertyMemberAst property)
    {
        var headerEnd = Math.Max(property.PropertyType?.Extent.EndOffset ?? 0,
            property.Attributes.Select(attribute => attribute.Extent.EndOffset).DefaultIfEmpty().Max());
        return owner.Tokens.FirstOrDefault(token => Within(token, property.Extent) &&
            token.Extent.StartOffset >= headerEnd &&
            token.Extent.StartOffset < (property.InitialValue?.Extent.StartOffset ?? property.Extent.EndOffset) &&
            (owner.Ast.IsEnum ? Names.Equals(token.Text, property.Name) :
                token is VariableToken variable && Names.Equals(variable.VariablePath.UserPath, property.Name)));
    }

    private static Token? FindMethodToken(Declaration owner, FunctionMemberAst method)
    {
        // The underlying function extent starts at the method name, after attributes and return type.
        if (method.Body.Parent is not FunctionDefinitionAst function) return null;
        var index = Array.FindIndex(owner.Tokens, token => token.Extent.StartOffset == function.Extent.StartOffset);
        return index >= 0 && Names.Equals(owner.Tokens[index].Text, method.Name) &&
            NextToken(owner.Tokens, index) is { Kind: TokenKind.LParen } ? owner.Tokens[index] : null;
    }

    private static Token? NextToken(Token[] tokens, int index) =>
        tokens.Skip(index + 1).FirstOrDefault(token => token.Kind is not (TokenKind.Comment or TokenKind.NewLine or TokenKind.LineContinuation));
    private static bool Within(Token token, IScriptExtent extent) =>
        token.Extent.StartOffset >= extent.StartOffset && token.Extent.EndOffset <= extent.EndOffset;
    private static bool HasError(ParseError[] errors, IScriptExtent extent) =>
        errors.Any(error => error.Extent.StartOffset < extent.EndOffset && error.Extent.EndOffset > extent.StartOffset);
}
