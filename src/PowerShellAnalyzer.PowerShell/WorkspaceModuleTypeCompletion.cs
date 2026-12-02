using System.Management.Automation.Language;
using System.Text;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class WorkspaceModuleTypeCompletion
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal sealed record Caller(string Workspace, string Path, ScriptBlockAst Script, Token[] Tokens);
    internal sealed record SourceType(TypeDefinitionAst Declaration, string Path, bool FromDraft);
    internal sealed record Imports(IReadOnlyDictionary<string, SourceType> Types, WorkspaceModuleExports Reader,
        WorkspaceModuleCompletion.ModuleBindings Bindings);

    internal static CompletionItem[]? Complete(WorkspaceCompletionRequest request, WorkspaceModuleCompletion.Preamble? preamble,
        WorkspaceModuleCompletion.RequirementContext requirements, Func<WorkspaceModuleCompletion.ModuleBindings, bool> confirmBindings,
        Func<string, int, CompletionItem[]> complete, CancellationToken token)
    {
        if (preamble is not { UsesVerifiedTypeRoute: true } ||
            ReadCaller(request, preamble) is not { } caller || FindSlot(caller.Tokens, request.CaretOffset) is not { } slot ||
            ReadImports(request, preamble, caller, requirements, token) is not { } imports ||
            slot.IsType && !imports.Types.Keys.Any(name => name.StartsWith(
                preamble.Text[slot.Start..request.CaretOffset], StringComparison.OrdinalIgnoreCase)) ||
            !slot.IsType && !caller.Tokens.Any(item => item.TokenFlags.HasFlag(TokenFlags.TypeName) && imports.Types.ContainsKey(item.Text)) ||
            BuildMetadata(imports.Types.Values.Select(type => type.Declaration), token) is not { } metadata ||
            !imports.Reader.IsCurrent() || !confirmBindings(imports.Bindings))
            return null;

        // Preserve the root param block, and leave the caller body unchanged so native
        // inference can follow typed parameters, assignments and constructor expressions.
        var offset = caller.Script.ParamBlock?.Extent.EndOffset ?? preamble.End;
        if (offset < preamble.End || offset > slot.Start && offset < slot.End) return null;
        var suffix = slot.End - request.CaretOffset;
        var insertsBeforeSlot = offset <= slot.Start;
        var delta = insertsBeforeSlot ? metadata.Length : 0;
        var insertionOffset = insertsBeforeSlot ? offset : offset - suffix;
        var projectedCaret = request.CaretOffset + delta;
        var projected = preamble.Text.Remove(request.CaretOffset, suffix).Insert(insertionOffset, metadata);
        var rows = complete(projected, projectedCaret);
        if (rows.Length == 0 || !imports.Reader.IsCurrent()) return null;
        var witness = WorkspaceModuleCompletion.WitnessNativeBindings(imports.Reader, imports.Bindings, requirements);
        var firstAllowed = insertsBeforeSlot ? offset + delta : 0;
        var lastAllowed = insertsBeforeSlot ? projected.Length : insertionOffset;
        var mapped = rows.Where(row => row.ReplacementIndex >= firstAllowed && row.ReplacementIndex <= projectedCaret &&
                row.ReplacementLength >= projectedCaret - row.ReplacementIndex && row.ReplacementIndex <= lastAllowed - row.ReplacementLength)
            .Select(row => row with
            {
                ReplacementIndex = row.ReplacementIndex - delta,
                ReplacementLength = row.ReplacementLength + suffix,
                SourceDiskWitness = witness
            }).ToArray();
        return mapped.Length == 0 ? null : mapped;
    }

    internal static Caller? ReadCaller(WorkspaceCompletionRequest request, WorkspaceModuleCompletion.Preamble preamble)
    {
        if (preamble.Imports.Count is 0 or > 12 || request.CaretOffset <= preamble.End || request.CaretOffset > preamble.Text.Length ||
            DiskSiblingSource.NormalizeLocalPath(request.WorkspaceRoot) is not { } workspace ||
            DiskSiblingSource.NormalizeLocalPath(request.Caller.SourcePath) is not { } path || !WorkspaceModuleExports.IsInside(workspace, path) ||
            PowerShellScriptParseService.ParseGuardedEditorSource(preamble.Text, out var tokens, out var errors) is not
                { BeginBlock: null, ProcessBlock: null, DynamicParamBlock: null, CleanBlock: null, EndBlock.Unnamed: true } script ||
            errors.Length > 64 || script.UsingStatements.Any(statement => statement.UsingStatementKind != UsingStatementKind.Namespace))
            return null;
        return new(workspace, path, script, tokens);
    }

    internal static Imports? ReadImports(WorkspaceCompletionRequest request, WorkspaceModuleCompletion.Preamble preamble,
        Caller caller, WorkspaceModuleCompletion.RequirementContext requirements, CancellationToken token)
    {
        if (preamble.Imports.Any(module => module.IsName) && requirements.ModulePath is null) return null;
        var reader = new WorkspaceModuleExports(request, token, requirements.ModulePath);
        var types = new Dictionary<string, SourceType>(Names);
        var typeBindings = new List<WorkspaceModuleCompletion.ModuleTypeBinding>();
        var usesCurrentDirectory = preamble.Imports.Any(module => module.UsingUsesCurrentDirectory);
        var neededDirectory = usesCurrentDirectory ? requirements.Directory : null;
        var callerDirectory = Path.GetDirectoryName(caller.Path)!;
        if (usesCurrentDirectory && neededDirectory is null) return null;
        foreach (var import in preamble.Imports)
        {
            token.ThrowIfCancellationRequested();
            var directory = import.UsingUsesCurrentDirectory ? neededDirectory : callerDirectory;
            if (reader.ReadUsingTypes(caller.Workspace, directory, import) is not { } source) return null;
            var scriptPath = source.Identity.ScriptPath;
            var fromDraft = request.OpenScripts.Any(buffer => string.Equals(
                DiskSiblingSource.NormalizeLocalPath(buffer.SourcePath), scriptPath,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
            foreach (var declaration in source.Types)
                if (types.Count >= 48 || !types.TryAdd(declaration.Name, new(declaration, scriptPath, fromDraft))) return null;
            if (source.Types.Count > 0)
                typeBindings.Add(new(source.Identity.Path, source.Types.ToDictionary(type => type.Name, type => type.Extent.Text, Names)));
        }

        if (types.Count == 0 || caller.Script.Find(node => node is TypeDefinitionAst type && types.ContainsKey(type.Name),
                searchNestedScriptBlocks: true) is not null)
            return null;

        var graph = reader.GetDependencyGraph(scriptRequirement: true);
        if (graph.Select(module => module.Name).Distinct(Names).Count() != graph.Count) return null;
        return new(types, reader, new(reader.LoaderCommands.ToArray(), reader.UsesFileBaseNames,
            graph, RequiredDirectory: neededDirectory, NamedModulePath: reader.UsedNamedLookup ? requirements.ModulePath : null,
            TypeBindings: typeBindings, HasRelativeImport: usesCurrentDirectory));
    }

    private static (int Start, int End, bool IsType)? FindSlot(Token[] tokens, int caret)
    {
        var atCaret = tokens.FirstOrDefault(token => token.Extent.StartOffset < caret && caret <= token.Extent.EndOffset);
        if (atCaret is null) return null;
        if (atCaret.TokenFlags.HasFlag(TokenFlags.TypeName)) return (atCaret.Extent.StartOffset, atCaret.Extent.EndOffset, true);
        if (atCaret.TokenFlags.HasFlag(TokenFlags.MemberName)) return (atCaret.Extent.StartOffset, atCaret.Extent.EndOffset, false);
        return atCaret.Extent.EndOffset == caret && atCaret.Kind is TokenKind.Dot or TokenKind.ColonColon or TokenKind.QuestionDot
            ? (caret, caret, false) : null;
    }

    private static string? BuildMetadata(IEnumerable<TypeDefinitionAst> declarations, CancellationToken token)
    {
        // Only names, modifiers and type constraints are generated here. Do not
        // carry attributes, initializers, defaults, or any authored method body.
        var text = new StringBuilder("\n");
        foreach (var type in declarations)
        {
            token.ThrowIfCancellationRequested();
            if (!IsIdentifier(type.Name) || !(type.IsEnum || type.IsClass) || type.Members.Count > 256) return null;
            text.Append(type.IsEnum ? "enum " : "class ").Append(type.Name);
            if (type.IsClass && type.BaseTypes.Count > 0)
            {
                text.Append(" : ");
                foreach (var (baseType, index) in type.BaseTypes.Select((item, index) => (item, index)))
                {
                    if (!IsTypeName(baseType.TypeName.FullName)) return null;
                    if (index > 0) text.Append(", ");
                    text.Append(baseType.TypeName.FullName);
                }
            }
            text.AppendLine(" {");
            foreach (var member in type.Members)
            {
                token.ThrowIfCancellationRequested();
                switch (member)
                {
                    case PropertyMemberAst property when IsIdentifier(property.Name):
                        if (type.IsEnum)
                        {
                            text.AppendLine(property.Name);
                            continue;
                        }
                        if (property.IsHidden) text.Append("hidden ");
                        if (property.IsStatic) text.Append("static ");
                        if (!AppendConstraint(property.PropertyType)) return null;
                        text.Append('$').AppendLine(property.Name);
                        break;
                    case FunctionMemberAst method when type.IsClass && IsIdentifier(method.Name):
                        if (method.IsHidden) text.Append("hidden ");
                        if (method.IsStatic) text.Append("static ");
                        if (!method.IsConstructor)
                        {
                            if (method.ReturnType is null) text.Append("[void] ");
                            else if (!AppendConstraint(method.ReturnType)) return null;
                        }
                        text.Append(method.Name).Append('(');
                        foreach (var (parameter, index) in method.Parameters.Select((item, index) => (item, index)))
                        {
                            if (index > 0) text.Append(", ");
                            var paramType = parameter.Attributes.OfType<TypeConstraintAst>().Take(2).ToArray();
                            if (!IsIdentifier(parameter.Name.VariablePath.UserPath) || paramType.Length > 1 ||
                                !AppendConstraint(paramType.FirstOrDefault())) return null;
                            text.Append('$').Append(parameter.Name.VariablePath.UserPath);
                        }
                        text.AppendLine(") { throw 'Declaration metadata only' }");
                        break;
                    default:
                        return null;
                }
                if (text.Length > 64 * 1024) return null;
            }
            text.AppendLine("}");
        }
        return text.Length <= 64 * 1024 ? text.ToString() : null;

        bool AppendConstraint(TypeConstraintAst? type)
        {
            if (type is null) return true;
            var name = type.TypeName.FullName;
            if (!IsTypeName(name)) return false;
            text.Append('[').Append(name).Append("] ");
            return true;
        }
    }

    private static bool IsTypeName(string name) => name.Length is > 0 and <= 512 &&
        UnqualifiedTypeLiteral.TryFindEnd($"[{name}]".AsSpan(), out var end) && end == name.Length + 1;

    private static bool IsIdentifier(string name) => name.Length is > 0 and <= 128 &&
        (char.IsLetter(name[0]) || name[0] == '_') && name.All(ch => char.IsLetterOrDigit(ch) || ch == '_');
}
