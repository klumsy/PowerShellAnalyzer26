using System.Management.Automation;
using System.Management.Automation.Language;
using System.Text.RegularExpressions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class DotSourcedDefinitionResolver
{
    private const int MaximumImports = 16;
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly Regex HelperSuffix = new(
        @"\A(?:/[A-Za-z0-9_](?:[A-Za-z0-9_. -]*[A-Za-z0-9_-])?)*/[A-Za-z0-9_][A-Za-z0-9_. -]*\.ps1\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static DotSourcedDefinitionLocation? Resolve(DotSourcedDefinitionRequest request, CancellationToken cancellationToken) =>
        ProjectDefinition(request, cancellationToken) is { Graph.NativeBindings: null } projection
            ? projection.GetCurrentLocation(cancellationToken) : null;

    internal static DefinitionProjection? ProjectDefinition(DotSourcedDefinitionRequest request, CancellationToken cancellationToken)
    {
        if (FindCallSite(request.WorkspaceRoot, request.Caller, request.CaretOffset, cancellationToken) is not { } site ||
            request.CaretOffset < site.Name.Extent.StartOffset || request.CaretOffset > site.Name.Extent.EndOffset ||
            site.LocalNames.Contains(site.Name.Value) ||
            ReadGraph(site, request.OpenScripts, cancellationToken) is not { } graph ||
            graph.Find(site.Name.Value) is not { } match)
        {
            return null;
        }

        var location = new DotSourcedDefinitionLocation(match.Source.Snapshot, match.NameToken.Text, match.NameToken.Extent.StartOffset)
        {
            DiskWitness = match.Source.DiskVersion is null ? null : CreateWitness(graph)
        };
        return new(location, graph);
    }

    internal static CallSite? FindCallSite(string workspaceRoot, WorkspaceScriptSnapshot caller, int caret,
        CancellationToken cancellationToken, int? reviewedInitializerOffset = null, bool resultProducer = false)
    {
        if ((uint)caret > (uint)caller.Text.Length || !caller.Text.Contains("PSScriptRoot", StringComparison.OrdinalIgnoreCase) ||
            DiskSiblingSource.NormalizeLocalPath(workspaceRoot) is not { } workspace ||
            DiskSiblingSource.NormalizeLocalPath(caller.SourcePath) is not { } callerPath ||
            !Path.GetExtension(callerPath).Equals(".ps1", StringComparison.OrdinalIgnoreCase) ||
            !IsWithinWorkspace(workspace, callerPath) ||
            PowerShellScriptParseService.ParseGuardedEditorSource(caller.Text, out var tokens, out var errors) is not
                { UsingStatements.Count: 0, Attributes.Count: 0 } script || errors.Length != 0 ||
            script.Find(node => node is CommandAst { InvocationOperator: TokenKind.Unknown, Parent: PipelineAst pipeline } candidate &&
                candidate.CommandElements[0] is StringConstantExpressionAst
                    { StringConstantType: StringConstantType.BareWord } word &&
                word.Extent.StartOffset <= caret && caret <= candidate.Extent.EndOffset &&
                ReferenceEquals(GetLeadingCommand(pipeline), candidate), searchNestedScriptBlocks: true) is not CommandAst command ||
            command.CommandElements[0] is not StringConstantExpressionAst name ||
            name.Value != name.Extent.Text || !CommandSignatureContext.IsCommandName(name.Value) || name.Value.Contains('\\') ||
            EditorDraftScope.FindInvocationBody(script, command, tokens, errors, allowNamedBlocks: true) is not { } body ||
            (resultProducer && command.Parent is PipelineAst producer
                ? SourceOutputCompletion.FindProducerStatement(producer, body.Block)
                : ReferenceEquals(command.Parent?.Parent, body.Block) ? command.Parent as PipelineAst : null) is not { } use ||
            body.Block.Traps is { Count: > 0 })
        {
            return null;
        }

        return body.Block.Unnamed
            ? FindOrdinaryCallSite(workspace, callerPath, script, body.Scope, body.Block, command, name, tokens, errors, cancellationToken,
                reviewedInitializerOffset, resultProducer ? use : null)
            : FindPipelineCallSite(workspace, callerPath, script, body.Scope, body.Block, command, name, tokens, errors, cancellationToken,
                resultProducer ? use : null);
    }

    private static CallSite? FindOrdinaryCallSite(string workspace, string callerPath, ScriptBlockAst script,
        ScriptBlockAst scope, NamedBlockAst block, CommandAst command, StringConstantExpressionAst name,
        Token[] tokens, ParseError[] errors, CancellationToken cancellationToken, int? reviewedInitializerOffset,
        StatementAst? resultUse)
    {
        var statements = block.Statements;
        if (!IsDeclarativeScript(script) ||
            EditorDraftScope.FindInvocationScope(script, command, tokens, errors) is null ||
            (!ReferenceEquals(scope, script) && !IsOrdinaryFunctionPrologue(scope, cancellationToken)) ||
            ReadImports(workspace, callerPath, statements, cancellationToken, allowCallerData: true) is not { Files.Count: > 0 } imports)
        {
            return null;
        }

        var localNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var useIndex = imports.StatementCount;
        while (useIndex < statements.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var statement = statements[useIndex];
            if (CallerLiteralSetup.ReadAssignedVariable(statement, cancellationToken) is { } assigned && !imports.UsesLoaderVariable(assigned) ||
                statement.Extent.StartOffset == reviewedInitializerOffset && IsLiteralInitializer(statement) ||
                SplatKeyCompletion.IsVerifiedSourceInitializer(statement, command))
            {
                useIndex++;
                continue;
            }
            if (statement is not FunctionDefinitionAst definition) break;
            if (ReadDeclaration(scope, definition, tokens, errors) is null)
            {
                return null;
            }
            localNames.Add(definition.Name);
            useIndex++;
        }

        if (useIndex == statements.Count || (resultUse is null
                ? !ReferenceEquals(GetDirectCommand(statements[useIndex]), command)
                : !ReferenceEquals(statements[useIndex], resultUse)))
        {
            return null;
        }

        return new(workspace, callerPath, imports, script, scope, tokens, command, name, localNames);
    }

    private static CallSite? FindPipelineCallSite(string workspace, string callerPath, ScriptBlockAst script,
        ScriptBlockAst scope, NamedBlockAst block, CommandAst command, StringConstantExpressionAst name,
        Token[] tokens, ParseError[] errors, CancellationToken cancellationToken, StatementAst? resultUse)
    {
        if (block.BlockKind is not (TokenKind.Begin or TokenKind.Process or TokenKind.End) ||
            scope.BeginBlock is not { Traps: null or { Count: 0 } } begin ||
            !HasStaticParameters(script, inlineParameters: null, cancellationToken) ||
            !ReferenceEquals(scope, script) && (scope.Parent is not FunctionDefinitionAst owner ||
                !HasStaticParameters(scope, owner.Parameters, cancellationToken)) ||
            ReadImports(workspace, callerPath, begin.Statements, cancellationToken, allowCallerData: true) is not { Files.Count: > 0 } imports)
        {
            return null;
        }

        var importCommands = imports.Files.Select(import => import.Command).ToHashSet();
        var context = new EditorDraftScope(scope, block, command.Extent.StartOffset, tokens, errors);
        if (!IsPrologue(begin, imports.StatementCount) || !ReferenceEquals(block, begin) && !IsPrologue(block, 0) ||
            scope.Find(node => context.MayRunBeforeCall(node) && (EditorDraftScope.ChangesCommandBindings(node) ||
                node is CommandAst { InvocationOperator: TokenKind.Dot } dot && !importCommands.Contains(dot)), searchNestedScriptBlocks: true) is not null)
        {
            return null;
        }

        // Previous process iterations and scoped definitions can affect the same name.
        var localNames = EditorDraftScope.FindScopeNodes(script).OfType<FunctionDefinitionAst>().Where(context.MayPrecede)
            .Select(CommandSignatureContext.UnqualifiedName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new(workspace, callerPath, imports, script, scope, tokens, command, name, localNames);

        bool IsPrologue(NamedBlockAst candidate, int start)
        {
            for (var i = start; i < candidate.Statements.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var statement = candidate.Statements[i];
                if (resultUse is null ? ReferenceEquals(GetLeadingCommand(statement), command) : ReferenceEquals(statement, resultUse))
                {
                    return true;
                }
                if (statement is FunctionDefinitionAst definition && CommandSignatureContext.IsDeclarationIn(candidate,
                        definition, CommandSignatureContext.GetFunctionNameToken(definition, tokens), tokens, errors, candidate.Extent.EndOffset) ||
                    CallerLiteralSetup.ReadAssignedVariable(statement, cancellationToken) is { } assigned && !imports.UsesLoaderVariable(assigned))
                {
                    continue;
                }
                return false;
            }
            return !ReferenceEquals(candidate, block);
        }
    }

    private static bool IsLiteralInitializer(StatementAst statement) => statement is AssignmentStatementAst
    {
        Operator: TokenKind.Equals,
        Left: VariableExpressionAst { VariablePath.IsUnqualified: true } target,
        Right: CommandExpressionAst { Redirections.Count: 0, Expression: ConstantExpressionAst or HashtableAst { KeyValuePairs.Count: 0 } }
    } && !target.VariablePath.UserPath.Equals("PSScriptRoot", StringComparison.OrdinalIgnoreCase);

    private static bool HasStaticParameters(ScriptBlockAst scope, IEnumerable<ParameterAst>? inlineParameters,
        CancellationToken cancellationToken) =>
        (scope.ParamBlock?.Parameters ?? inlineParameters)?.Any(parameter => parameter.Name.VariablePath.UserPath.Equals(
            "PSScriptRoot", StringComparison.OrdinalIgnoreCase)) != true &&
        DraftFunctionSignature.Read(scope, inlineParameters, cancellationToken) is not null;

    private static bool IsOrdinaryFunctionPrologue(ScriptBlockAst scope, CancellationToken cancellationToken)
    {
        // Only this body's own leading imports are known. Neither invocation order in the
        // parent nor the runspace that will eventually call the function establishes a scope.
        if (scope is not
            {
                Parent: FunctionDefinitionAst owner,
                UsingStatements.Count: 0, BeginBlock: null, ProcessBlock: null, CleanBlock: null
            })
        {
            return false;
        }

        return HasStaticParameters(scope, owner.Parameters, cancellationToken);
    }

    internal static HelperGraph? ReadGraph(CallSite site, IReadOnlyList<WorkspaceScriptSnapshot> snapshots,
        CancellationToken cancellationToken)
    {
        if (ReadGraph(site.WorkspaceRoot, site.CallerPath, site.Imports, snapshots, cancellationToken) is not { } graph) return null;
        if (graph.NativeBindings is not { } bindings) return graph;
        // An unknown enclosing caller can change the loader or supply a constrained variable slot.
        if (!ReferenceEquals(site.Scope, site.Script) || bindings.PathVariables?.Any(variable =>
                site.Scope.ParamBlock?.Parameters.Any(parameter => Names.Equals(parameter.Name.VariablePath.UserPath, variable.UserPath)) == true) == true ||
            bindings.Commands.Any(name => !name.Contains('\\') && site.Script.Find(node => node is FunctionDefinitionAst function &&
                Names.Equals(CommandSignatureContext.UnqualifiedName(function), name), searchNestedScriptBlocks: true) is not null))
            return null;
        return graph;
    }

    internal static HelperGraph? ReadVerifiedBufferImports(DotSourcedDefinitionRequest request, ScriptBlockAst script,
        IReadOnlyList<CommandAst> precedingDots, ParseError[] errors, CancellationToken cancellationToken)
    {
        if (DiskSiblingSource.NormalizeLocalPath(request.WorkspaceRoot) is not { } workspace ||
            DiskSiblingSource.NormalizeLocalPath(request.Caller.SourcePath) is not { } callerPath ||
            !Path.GetExtension(callerPath).Equals(".ps1", StringComparison.OrdinalIgnoreCase) ||
            !IsWithinWorkspace(workspace, callerPath) || script.EndBlock?.Statements is not { } statements ||
            ReadImports(workspace, callerPath, statements, cancellationToken, allowCallerData: true) is not { Files.Count: > 0 } imports ||
            imports.Files.Count != precedingDots.Count || !imports.Files.Select(import => import.Command).SequenceEqual(precedingDots) ||
            errors.Any(error => error.Extent.StartOffset < statements[imports.StatementCount - 1].Extent.EndOffset))
        {
            return null;
        }

        return ReadGraph(workspace, callerPath, imports, request.OpenScripts, cancellationToken) is { NativeBindings: null } graph ? graph : null;
    }

    private static HelperGraph? ReadGraph(string workspace, string callerPath, Prologue imports,
        IReadOnlyList<WorkspaceScriptSnapshot> snapshots, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!DiskSiblingSource.IsOrdinaryFile(callerPath, cancellationToken))
        {
            return null;
        }

        var open = new Dictionary<string, WorkspaceScriptSnapshot?>(Paths);
        foreach (var snapshot in snapshots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DiskSiblingSource.NormalizeLocalPath(snapshot.SourcePath) is { } path && !open.TryAdd(path, snapshot))
            {
                open[path] = null;
            }
        }

        var directory = Path.GetDirectoryName(callerPath)!;
        var sources = new List<HelperSource>();
        var ordered = new List<Declaration>();
        var winners = new Dictionary<string, Declaration?>(Names);
        var loaders = new HashSet<string>(Names);
        var variables = new Dictionary<string, VariablePath>(Names);
        var remaining = MaximumImports;
        if (!Visit(imports) || loaders.Any(name => !name.Contains('\\') && winners.ContainsKey(name)))
        {
            return null;
        }

        var bindings = loaders.Count == 0 && variables.Count == 0 ? null : new WorkspaceModuleCompletion.ModuleBindings(
            loaders.ToArray(), false, [], null, null, PathVariables: variables.Values.ToArray());
        return new(callerPath, sources, ordered.Where(item => ReferenceEquals(winners[item.Definition.Name], item)).ToArray(), bindings);

        bool Visit(Prologue prologue)
        {
            foreach (var import in prologue.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = import.Path;
                if (import.Loader is { } loader) loaders.Add(loader);
                if (import.Variable is { } variable) variables.TryAdd(variable.UserPath, variable);
                if (remaining-- == 0 || ReadSource(path) is not { } source ||
                    ParseScript(source.Snapshot.Text, out var tokens, out var errors) is not { EndBlock.Statements: { } statements } helper ||
                    ReadImports(workspace, path, statements, cancellationToken) is not { } nested || !Visit(nested))
                {
                    return false;
                }

                sources.Add(source);
                var declaredHere = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (var index = nested.StatementCount; index < statements.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (statements[index] is not FunctionDefinitionAst definition ||
                        ReadDeclaration(helper, definition, tokens, errors) is not { } name)
                    {
                        return false;
                    }

                    // Imports run in lexical order; each helper's own declarations follow its imports.
                    // Keep the existing ambiguity rule for repeated names in a single file.
                    var declaration = new Declaration(source, definition, name);
                    ordered.Add(declaration);
                    winners[definition.Name] = declaredHere.Add(definition.Name) ? declaration : null;
                }
            }
            return true;
        }

        HelperSource? ReadSource(string path)
        {
            var relative = Path.GetRelativePath(directory, path).Replace(Path.DirectorySeparatorChar, '/');
            // A present buffer is authoritative, even if dirty, invalid, or empty.
            if (open.TryGetValue(path, out var snapshot))
            {
                return snapshot is not null && DiskSiblingSource.IsOrdinaryFile(path, cancellationToken)
                    ? new(path, relative, snapshot, null) : null;
            }
            return DiskSiblingSource.Read(path, cancellationToken) is { } disk
                ? new(path, relative, new(path, disk.Text, 0), disk.Version) : null;
        }
    }

    private static Token? ReadDeclaration(ScriptBlockAst script, FunctionDefinitionAst definition,
        Token[] tokens, ParseError[] errors) =>
        CommandSignatureContext.GetFunctionNameToken(definition, tokens) is { } name &&
        CommandSignatureContext.IsRootDeclaration(script, definition, name, tokens, errors, script.Extent.EndOffset)
            ? name : null;

    internal sealed record CallSite(string WorkspaceRoot, string CallerPath, Prologue Imports, ScriptBlockAst Script, ScriptBlockAst Scope,
        Token[] Tokens, CommandAst Command, StringConstantExpressionAst Name, IReadOnlySet<string> LocalNames)
    {
        public bool CanReadLiteralChoices => !DraftFunctionSignature.ShadowsLiteralChoices(Script);
    }

    internal sealed record Declaration(HelperSource Source, FunctionDefinitionAst Definition, Token NameToken);

    internal sealed record HelperSource(string Path, string RelativePath, WorkspaceScriptSnapshot Snapshot, DiskSiblingSource.Stamp? DiskVersion);

    internal sealed record HelperGraph(string CallerPath, IReadOnlyList<HelperSource> Sources, IReadOnlyList<Declaration> Declarations,
        WorkspaceModuleCompletion.ModuleBindings? NativeBindings)
    {
        public Declaration? Find(string name) => Declarations.FirstOrDefault(item => item.Definition.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        public bool IsCurrent(CancellationToken cancellationToken) =>
            DiskSiblingSource.IsOrdinaryFile(CallerPath, cancellationToken) && Sources.All(source => source.DiskVersion is { } stamp
                ? DiskSiblingSource.IsCurrent(source.Path, stamp, cancellationToken)
                : DiskSiblingSource.IsOrdinaryFile(source.Path, cancellationToken));
    }

    internal sealed record DefinitionProjection(DotSourcedDefinitionLocation Location, HelperGraph Graph)
    {
        public DotSourcedDefinitionLocation? GetCurrentLocation(CancellationToken cancellationToken) =>
            Graph.IsCurrent(cancellationToken) ? Location : null;
    }

    internal static IDefinitionDiskWitness CreateWitness(HelperGraph graph) => new DiskWitness(graph);

    private sealed class DiskWitness(HelperGraph graph) : IDefinitionDiskWitness
    {
        public Task<bool> IsCurrentAsync(CancellationToken cancellationToken) =>
            Task.Run(() => graph.IsCurrent(cancellationToken), cancellationToken);
    }

    private static ScriptBlockAst? ParseScript(string source, out Token[] tokens, out ParseError[] errors)
    {
        var script = PowerShellScriptParseService.ParseGuardedEditorSource(source, out tokens, out errors);
        return errors.Length == 0 && script is not null && IsDeclarativeScript(script) ? script : null;
    }

    private static bool IsDeclarativeScript(ScriptBlockAst script) => script is
    {
        UsingStatements.Count: 0, Attributes.Count: 0, ParamBlock: null,
        BeginBlock: null, ProcessBlock: null, CleanBlock: null, DynamicParamBlock: null,
        EndBlock: { Unnamed: true, Traps: null or { Count: 0 } }
    };

    private static CommandAst? GetLeadingCommand(StatementAst statement) =>
        statement is PipelineAst { Background: false, PipelineElements: [CommandAst { Redirections.Count: 0 } command, ..] } ? command : null;

    private static CommandAst? GetDirectCommand(StatementAst statement) =>
        statement is PipelineAst { Background: false, PipelineElements: [CommandAst { Redirections.Count: 0 } command] } ? command : null;

    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal sealed record HelperImport(string Path, CommandAst Command, string? Loader, VariablePath? Variable);
    internal sealed record Prologue(IReadOnlyList<HelperImport> Files, int StatementCount)
    {
        internal bool UsesLoaderVariable(string name) => Files.Any(import => Names.Equals(name, import.Variable?.UserPath));
    }

    private static Prologue? ReadImports(string workspace, string sourcePath, IReadOnlyList<StatementAst> statements,
        CancellationToken cancellationToken, bool allowCallerData = false)
    {
        var imports = new List<HelperImport>();
        var directory = Path.GetDirectoryName(sourcePath)!;
        var variables = new HashSet<string>(Names);
        HashSet<string>? callerVariables = allowCallerData ? new(Names) : null;
        var index = 0;
        while (index < statements.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var command = GetDirectCommand(statements[index]);
            var assigned = ReadPathAssignment(statements[index]);
            VariablePath? variable = null;
            string? loader = null;
            string? relative;
            if (command is { InvocationOperator: TokenKind.Dot })
            {
                if (command.CommandElements is not [ExpressionAst operand]) return null;
                (relative, loader) = ReadHelperPath(operand);
            }
            else if (assigned is { } initializer && index + 1 < statements.Count && GetDirectCommand(statements[index + 1]) is
                { InvocationOperator: TokenKind.Dot, CommandElements: [VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true } operand] } dot &&
                Names.Equals(initializer.Variable.UserPath, operand.VariablePath.UserPath))
            {
                if (!variables.Add(initializer.Variable.UserPath) || callerVariables?.Contains(initializer.Variable.UserPath) == true) return null;
                (variable, relative, loader) = initializer;
                command = dot;
                index++;
            }
            else if (callerVariables is not null && CallerLiteralSetup.ReadAssignedVariable(statements[index], cancellationToken) is { } data)
            {
                if (variables.Contains(data)) return null;
                callerVariables.Add(data);
                index++;
                continue;
            }
            else break;
            if (imports.Count == MaximumImports || relative is null ||
                DiskSiblingSource.NormalizeLocalPath(Path.Combine(directory, relative.Replace('/', Path.DirectorySeparatorChar))) is not { } helper ||
                loader is not null && helper.AsSpan().IndexOfAny("[]*?") >= 0 ||
                Paths.Equals(sourcePath, helper) || !IsWithinWorkspace(workspace, helper))
            {
                return null;
            }
            imports.Add(new(helper, command, loader, variable));
            index++;
        }
        return new(imports, index);
    }

    private static (VariablePath Variable, string Relative, string? Loader)? ReadPathAssignment(StatementAst statement)
    {
        if (statement is not AssignmentStatementAst { Operator: TokenKind.Equals,
                Left: VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true } target } assignment ||
            !WorkspaceModuleFolderLoad.IsOrdinaryLoaderVariable(target.VariablePath.UserPath)) return null;
        var (relative, loader) = assignment.Right switch
        {
            CommandExpressionAst { Redirections.Count: 0, Expression: var expression } => ReadHelperPath(expression),
            PipelineAst { Background: false, PipelineElements: [CommandAst command] } when
                WorkspaceModuleFolderLoad.ReadJoinedPath(command) is { } joined => ReadHelperJoin(joined),
            _ => (null, null)
        };
        return relative is null ? null : (target.VariablePath, relative, loader);
    }

    private static (string? Relative, string? Loader) ReadHelperPath(ExpressionAst expression) => expression is ExpandableStringExpressionAst path
        ? (GetHelperRelativePath(path), null) : ReadHelperJoin(WorkspaceModuleFolderLoad.ReadJoinedPath(expression));

    private static (string?, string?) ReadHelperJoin(WorkspaceModuleFolderLoad.JoinedPath? joined) =>
        joined is not null && HelperSuffix.IsMatch("/" + joined.Relative) ? (joined.Relative, joined.Command) : (null, null);

    internal static string? GetHelperRelativePath(ExpandableStringExpressionAst path)
    {
        if (path is not
            {
                StringConstantType: StringConstantType.DoubleQuoted,
                NestedExpressions: [VariableExpressionAst { VariablePath.IsUnqualified: true } root]
            } || !root.VariablePath.UserPath.Equals("PSScriptRoot", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // Accept only literal descendant components: no escapes, traversal,
        // provider qualifiers, or text before the script root.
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
        return suffix.Length <= 4096 && HelperSuffix.IsMatch(suffix) ? suffix[1..].ToString() : null;
    }

    private static bool IsWithinWorkspace(string workspace, string path)
    {
        var relative = Path.GetRelativePath(workspace, path);
        return relative is not ("." or "..") && !Path.IsPathRooted(relative) &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
}
