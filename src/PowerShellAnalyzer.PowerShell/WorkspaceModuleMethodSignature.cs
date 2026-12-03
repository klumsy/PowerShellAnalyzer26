using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class WorkspaceModuleMethodSignature
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal sealed record Selection(CommandSignatureHelp Help, WorkspaceModuleCompletion.ModuleBindings Bindings);

    internal static string? FindTypeName(MethodSignatureContext method)
    {
        if (method.Name.Length == 0 || method.Call.GenericTypeArguments is { Count: > 0 }) return null;
        if (method.Call.Static) return SimpleName((method.Call.Expression as TypeExpressionAst)?.TypeName);
        return SimpleName(method.DraftReceiver?.DeclaredType) ??
            FindExpressionType(method.DraftReceiver?.Initializer ?? method.Call.Expression);
    }

    internal static Selection? Read(WorkspaceSignatureHelpRequest request, WorkspaceModuleCompletion.Preamble preamble,
        WorkspaceModuleCompletion.RequirementContext requirements, MethodSignatureContext method, string typeName,
        CancellationToken token)
    {
        var input = new WorkspaceCompletionRequest(request.WorkspaceRoot, request.Caller, request.CaretOffset, request.OpenScripts);
        if (WorkspaceModuleTypeCompletion.ReadCaller(input, preamble) is not { } caller ||
            WorkspaceModuleTypeCompletion.ReadImports(input, preamble, caller, requirements, token) is not { } imports ||
            !imports.Types.TryGetValue(typeName, out var type) || !type.Declaration.IsClass ||
            Project(method, type, imports.Types, token) is not { } help || !imports.Reader.IsCurrent())
            return null;
        return new(help with
        {
            SourceFileName = Path.GetRelativePath(caller.Workspace, type.Path).Replace(Path.DirectorySeparatorChar, '/'),
            SourceDiskWitness = WorkspaceModuleCompletion.WitnessNativeBindings(imports.Reader, imports.Bindings, requirements)
        }, imports.Bindings);
    }

    private static CommandSignatureHelp? Project(MethodSignatureContext context, WorkspaceModuleTypeCompletion.SourceType type,
        IReadOnlyDictionary<string, WorkspaceModuleTypeCompletion.SourceType> types, CancellationToken token)
    {
        var isConstructor = context.Call.Static && Names.Equals(context.Name, "new");
        var declaration = type.Declaration;
        var candidates = new List<CommandSignatureSet>();
        var seenTypes = new HashSet<string>(Names);
        var seenOverloads = new HashSet<string>(Names);
        var selected = 0;
        (bool TooShort, int NegativeExactMatches, int ArityDistance)? best = null;
        var argumentCount = Math.Max(context.ArgumentIndex + 1, context.Call.Arguments?.Count ?? 0);
        var atEmptyOpening = argumentCount == 1 && context.ArgumentIndex == 0 && context.Call.Arguments is null or { Count: 0 };
        if (atEmptyOpening) argumentCount = 0;
        string? canonical = null;

        for (TypeDefinitionAst? owner = declaration; owner is not null && seenTypes.Count < 8 && seenTypes.Add(owner.Name);
            owner = isConstructor ? null : ReadBase(owner, types))
        {
            token.ThrowIfCancellationRequested();
            if (owner.Members.Count > 256) return null;
            var methods = owner.Members.OfType<FunctionMemberAst>().Where(member => isConstructor
                ? member.IsConstructor && !member.IsStatic
                : !member.IsConstructor && member.IsStatic == context.Call.Static && Names.Equals(member.Name, context.Name)).ToArray();
            if (isConstructor && methods.Length == 0)
            {
                Add("new", "[" + declaration.Name + "]", []);
                break;
            }
            foreach (var method in methods)
            {
                token.ThrowIfCancellationRequested();
                if (method.Parameters.Count > 64) continue;
                var parameters = new List<CommandSignatureParameter>();
                foreach (var parameter in method.Parameters)
                {
                    var constraints = parameter.Attributes.OfType<TypeConstraintAst>().Take(2).ToArray();
                    if (constraints.Length > 1 || ReadType(constraints.FirstOrDefault(), "object") is not { } name) break;
                    parameters.Add(new(parameter.Name.VariablePath.UserPath, name, true, parameters.Count, false));
                }
                if (parameters.Count != method.Parameters.Count || ReadType(method.ReturnType, "void") is not { } result) continue;
                var prefix = isConstructor ? "[" + declaration.Name + "]" :
                    (method.IsStatic ? "static " : string.Empty) + "[" + result + "]";
                Add(isConstructor ? "new" : method.Name, prefix, parameters.ToArray());
                if (candidates.Count >= 100) break;
            }
            if (candidates.Count >= 100) break;
        }

        return canonical is null ? null : new(canonical, context.Name, declaration.Name, candidates, selected,
            type.FromDraft ? CommandSignatureSource.LocalModuleDraft : CommandSignatureSource.LocalModuleDisk)
        {
            IsPowerShellMethod = true,
            InvocationStartOffset = context.Call.Expression.Extent.StartOffset,
            InvocationNameEndOffset = context.OpenEnd
        };

        void Add(string name, string prefix, CommandSignatureParameter[] parameters)
        {
            // Ignore parameter names when an explicitly declared overload replaces the same base slot.
            if (!seenOverloads.Add(string.Join("|", parameters.Select(parameter => parameter.TypeName)))) return;
            canonical ??= name;
            var exact = 0;
            for (var index = 0; index < Math.Min(parameters.Length, context.LiteralArgumentTypes.Length); index++)
                if (context.LiteralArgumentTypes[index] is { } literal &&
                    (Names.Equals(parameters[index].TypeName, MethodSignatureContext.FormatType(literal, qualified: true)) ||
                     Names.Equals(parameters[index].TypeName, literal.FullName)))
                    exact++;
            var score = (parameters.Length < argumentCount, -exact, Math.Abs(parameters.Length - argumentCount));
            if (best is null || score.CompareTo(best.Value) < 0)
            {
                selected = candidates.Count;
                best = score;
            }
            var syntax = $"{prefix} {canonical}({string.Join(", ", parameters.Select(parameter => $"[{parameter.TypeName}] ${parameter.Name}"))})";
            candidates.Add(new(syntax, syntax, false,
                context.ArgumentIndex < parameters.Length ? parameters[context.ArgumentIndex].Name : null, parameters));
        }
    }

    private static TypeDefinitionAst? ReadBase(TypeDefinitionAst type,
        IReadOnlyDictionary<string, WorkspaceModuleTypeCompletion.SourceType> types) =>
        type.BaseTypes.FirstOrDefault() is { } parent && SimpleName(parent.TypeName) is { } name &&
        types.TryGetValue(name, out var source) && source.Declaration.IsClass ? source.Declaration : null;

    internal static string? SimpleName(ITypeName? type) => type is TypeName && ReadTypeName(type) is { } name &&
        name.All(ch => char.IsLetterOrDigit(ch) || ch == '_') ? name : null;

    private static string? ReadType(TypeConstraintAst? constraint, string fallback) =>
        constraint is null ? fallback : ReadTypeName(constraint.TypeName);

    private static string? ReadTypeName(ITypeName type) =>
        type.FullName.Length is > 0 and <= 512 && SignatureMetadataSafety.IsUnqualifiedType(type) ? type.FullName : null;

    internal static string? FindExpressionType(ExpressionAst expression)
    {
        // Constructor arguments, casts, and the initializer are inspected as AST only.
        for (var depth = 0; depth < 8 && expression is ParenExpressionAst
            { Pipeline: PipelineAst { PipelineElements: [CommandExpressionAst { Redirections.Count: 0 } inner] } }; depth++)
            expression = inner.Expression;
        return expression switch
        {
            ConvertExpressionAst cast => SimpleName(cast.Type.TypeName),
            InvokeMemberExpressionAst
            {
                Static: true, GenericTypeArguments: null or { Count: 0 }, Expression: TypeExpressionAst type,
                Member: StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } name
            } constructor when Names.Equals(name.Value, "new") && constructor.Extent.Text.EndsWith(')') => SimpleName(type.TypeName),
            _ => null
        };
    }
}
