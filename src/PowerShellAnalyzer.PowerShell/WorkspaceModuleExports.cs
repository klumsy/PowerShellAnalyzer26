using System.Management.Automation;
using System.Management.Automation.Language;
using System.Text.RegularExpressions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal sealed partial class WorkspaceModuleExports(WorkspaceCompletionRequest request, CancellationToken token, string? modulePath = null)
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? Names : StringComparer.Ordinal;
    private const int MaximumNestedModules = 12;
    private const int MaximumScriptDepth = 8;
    private const int MaximumSourceReads = 64;
    private const int MaximumSourceCharacters = 2 * 1024 * 1024;
    private static readonly Regex LocalPath = new(
        @"\A(?:[A-Za-z0-9_][A-Za-z0-9_. -]*[/\\])*[A-Za-z0-9_][A-Za-z0-9_. -]*\.ps(?:m|d)1\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private readonly List<(string Path, DiskSiblingSource.Stamp? Stamp)> _reads = [];
    private readonly List<WorkspaceModuleFolderLoad.Snapshot> _folderReads = [];
    private readonly Dictionary<string, Module> _modules = new(Paths);
    private readonly HashSet<string> _activeModules = new(Paths);
    private readonly List<WorkspaceNamedModuleLookup.Selection> _namedReads = [];
    internal HashSet<string> LoaderCommands { get; } = new(Names);
    internal bool UsesFileBaseNames { get; private set; }
    internal bool UsedNamedLookup => _namedReads.Count != 0;
    internal bool UsesNestedManifests => _modules.Values.Any(module => module.Nested.Length > 0);
    internal bool UsesCommandPrefixes { get; private set; }
    internal IReadOnlyList<ModuleIdentity> GetDependencyGraph(bool scriptRequirement) => scriptRequirement || UsedNamedLookup ||
        UsesNestedManifests || _modules.Values.Any(module => module.Required.Length > 0)
        ? _modules.Values.Select(module => module.Identity).ToArray() : [];
    private int _readCharacters;

    internal sealed record Export(string Name, string Module, string RelativePath, FunctionDefinitionAst Function, bool LiteralValues,
        WorkspaceScriptSnapshot Source, bool FromDraft, int NameOffset)
    {
        internal bool IsAlias { get; init; }
        internal bool IsPrefixed { get; init; }
        internal WorkspaceModuleRenameScope? RenameScope { get; init; }
        internal bool CanQualify => !IsPrefixed || !IsAlias;
    }

    internal sealed record ModuleIdentity(string Name, string Path, string ScriptPath, Version Version, Guid Guid);
    internal sealed record UsingTypeDeclaration(TypeDefinitionAst Ast, WorkspaceScriptSnapshot Source, Token[] Tokens, bool FromDraft);
    internal sealed record UsingTypeSource(ModuleIdentity Identity, IReadOnlyList<UsingTypeDeclaration> Types);

    private sealed record Definition(FunctionDefinitionAst Function, int Offset, WorkspaceScriptSnapshot Source,
        bool FromDraft, bool LiteralValues);
    private sealed record Manifest(string? Root, Requirement[] Nested, string[]? Functions, string[]? Aliases,
        Requirement[] Required, Version Version, Guid Guid, string? DefaultPrefix);
    private sealed record Module(ModuleIdentity Identity, Export[] Exports, Module[] Required, Module[] Nested,
        UsingTypeDeclaration[] RootTypes, IReadOnlyDictionary<string, Definition> Functions, IReadOnlyDictionary<string, string> Aliases,
        string? DefaultPrefix)
    {
        internal int Depth { get; } = Required.Concat(Nested).Select(child => child.Depth + 1).DefaultIfEmpty().Max();
    }

    public bool IsCurrent() => CheckSources(request.Caller.SourcePath, _reads, _folderReads, modulePath, _namedReads, token);

    internal IDefinitionDiskWitness CreateWitness() => new Witness(request.Caller.SourcePath, _reads.ToArray(), _folderReads.ToArray(),
        modulePath, _namedReads.ToArray());

    private static bool CheckSources(string caller, IReadOnlyList<(string Path, DiskSiblingSource.Stamp? Stamp)> reads,
        IReadOnlyList<WorkspaceModuleFolderLoad.Snapshot> folders, string? modulePath,
        IReadOnlyList<WorkspaceNamedModuleLookup.Selection> named, CancellationToken cancellationToken) =>
        (named.Count == 0 || modulePath is not null && WorkspaceNamedModuleLookup.ReadModulePath() == modulePath &&
            named.All(selection => selection.IsCurrent(modulePath, cancellationToken))) &&
        DiskSiblingSource.IsOrdinaryFile(caller, cancellationToken) && folders.All(folder => folder.IsCurrent(cancellationToken)) &&
        reads.All(read => read.Stamp is { } stamp ? DiskSiblingSource.IsCurrent(read.Path, stamp, cancellationToken) :
            DiskSiblingSource.IsOrdinaryFile(read.Path, cancellationToken));

    private sealed record Witness(string Caller, (string Path, DiskSiblingSource.Stamp? Stamp)[] Reads,
        WorkspaceModuleFolderLoad.Snapshot[] Folders, string? ModulePath, WorkspaceNamedModuleLookup.Selection[] Named) : IDefinitionDiskWitness
    {
        public Task<bool> IsCurrentAsync(CancellationToken cancellationToken) =>
            Task.Run(() => CheckSources(Caller, Reads, Folders, ModulePath, Named, cancellationToken), cancellationToken);
    }

    internal static string? ResolvePath(string workspace, string directory, string relative, bool scriptModuleOnly = false)
    {
        if (relative.Length > 4096)
            return null;
        relative = relative.Replace('\\', '/');
        // Only leading parent steps are accepted, and none may leave the
        // workspace. The caller's own path still needs an ordinary-file witness.
        while (!scriptModuleOnly && relative.StartsWith("../", StringComparison.Ordinal))
        {
            if (Path.GetRelativePath(workspace, directory) is "." || Path.GetDirectoryName(directory) is not { } parent)
                return null;
            directory = parent;
            relative = relative[3..];
        }
        if (scriptModuleOnly && relative.StartsWith("./", StringComparison.Ordinal))
            relative = relative[2..];
        if (!LocalPath.IsMatch(relative) || scriptModuleOnly && !relative.EndsWith(".psm1", StringComparison.OrdinalIgnoreCase))
            return null;
        var safeRelative = relative.Replace('/', Path.DirectorySeparatorChar);
        if (DiskSiblingSource.NormalizeLocalPath(Path.Combine(directory, safeRelative)) is not { } path)
            return null;
        return IsInside(workspace, path) ? path : null;
    }

    internal static bool IsInside(string workspace, string path)
    {
        var relative = Path.GetRelativePath(workspace, path);
        // GetRelativePath can fold case on macOS even on a case-sensitive volume.
        return relative is not (".." or ".") && !Path.IsPathRooted(relative) &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            Paths.Equals(Path.GetFullPath(relative, workspace), path);
    }

    public IReadOnlyList<Export>? Read(string workspace, string path, string? prefix = null) => ReadModule(workspace, path, depth: 0) is { } module
        ? ReadClosure(module, prefix) : null;

    internal IReadOnlyList<Export>? ReadScriptRequirement(string workspace, string? currentDirectory, Requirement requirement,
        string? prefix = null) =>
        ReadRequirement(workspace, currentDirectory, requirement, depth: 0) is { } module ? ReadClosure(module, prefix) : null;

    internal UsingTypeSource? ReadUsingTypes(string workspace, string? directory, Requirement import)
    {
        var module = ReadRequirement(workspace, directory, import, depth: 0);
        // PowerShell using module brings in declarations made in the root script,
        // not types from NestedModules or files dot-sourced by that script.
        return module is null ? null : new(module.Identity, module.RootTypes);
    }

    private Module? ReadRequirement(string workspace, string? directory, Requirement requirement, int depth)
    {
        if (!requirement.IsName)
            return ResolveRequirementPath(workspace, directory, requirement.Path) is { } path &&
                ReadModule(workspace, path, depth) is { } local && requirement.Matches(local.Identity) ? local : null;
        if (modulePath is null || _namedReads.Count >= MaximumSourceReads ||
            WorkspaceNamedModuleLookup.Find(workspace, modulePath, requirement, token) is not { } named ||
            ReadModule(workspace, named.Path, depth) is not { } module || !requirement.Matches(module.Identity) ||
            named.DirectoryVersion is { } version && module.Identity.Version != version) return null;
        _namedReads.Add(new(workspace, requirement, named));
        return module;
    }

    private IReadOnlyList<Export> ReadClosure(Module module, string? prefix)
    {
        var visited = new HashSet<string>(Paths);
        var exports = new List<Export>();
        Collect(module, prefix);
        return exports;

        void Collect(Module entry, string? overridePrefix = null)
        {
            if (!visited.Add(entry.Identity.Path)) return;
            foreach (var dependency in entry.Required) Collect(dependency);
            var effectivePrefix = overridePrefix is { Length: > 0 } ? overridePrefix : entry.DefaultPrefix;
            UsesCommandPrefixes |= effectivePrefix is { Length: > 0 };
            exports.AddRange(WithPrefix(entry.Exports, effectivePrefix));
        }
    }

    internal static bool IsLiteralPrefix(string value) => value.Length <= 64 && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static IEnumerable<Export> WithPrefix(IReadOnlyList<Export> exports, string? prefix) => string.IsNullOrEmpty(prefix)
        ? exports : exports.Select(export => export with { Name = PrefixName(export.Name, prefix), IsPrefixed = true });

    internal static string PrefixName(string name, string prefix) => name.IndexOf('-') is > 0 and var hyphen
        ? string.Concat(name.AsSpan(0, hyphen + 1), prefix, name.AsSpan(hyphen + 1)) : prefix + name;

    private Module? ReadModule(string workspace, string path, int depth)
    {
        token.ThrowIfCancellationRequested();
        if (depth > MaximumScriptDepth || !_activeModules.Add(path)) return null;
        try
        {
            if (_modules.TryGetValue(path, out var verified))
                return depth + verified.Depth <= MaximumScriptDepth ? verified : null;
            if (ReadModuleCore(workspace, path, depth) is not { } module) return null;
            _modules.Add(path, module);
            return module;
        }
        finally { _activeModules.Remove(path); }
    }

    private Module? ReadModuleCore(string workspace, string path, int depth)
    {
        token.ThrowIfCancellationRequested();
        var module = Path.GetFileNameWithoutExtension(path);
        var definitions = new Dictionary<string, Definition>(Names);
        var aliases = new Dictionary<string, string>(Names);
        Manifest? manifest = null;
        var required = new List<Module>();
        var nested = new List<Module>();
        var rootTypes = new List<UsingTypeDeclaration>();
        var renameSources = new List<WorkspaceScriptSnapshot>();
        var functionLists = new List<WorkspaceModuleExportList>();
        var scriptPath = path;
        if (path.EndsWith(".psd1", StringComparison.OrdinalIgnoreCase))
        {
            if (ReadSource(path) is not { } data || ReadManifest(data.Snapshot.Text) is not { } parsed)
                return null;
            manifest = parsed;
            var directory = Path.GetDirectoryName(path)!;
            var modulePaths = new HashSet<string>(Paths);
            foreach (var requirement in manifest.Required)
            {
                if (ReadRequirement(workspace, directory, requirement, depth + 1) is not { } dependency ||
                    !modulePaths.Add(dependency.Identity.Path) || WithPrefix(dependency.Exports, dependency.DefaultPrefix).Any(ShadowsLoader))
                    return null;
                required.Add(dependency);
            }
            foreach (var requirement in manifest.Nested)
            {
                var name = requirement.Path.Replace('\\', '/');
                if (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];
                if (name.StartsWith("../", StringComparison.Ordinal) ||
                    ResolvePath(workspace, directory, name) is not { } pathToChild || !modulePaths.Add(pathToChild))
                    return null;
                if (pathToChild.EndsWith(".psd1", StringComparison.OrdinalIgnoreCase))
                {
                    if (ReadModule(workspace, pathToChild, depth + 1) is not { } child || !requirement.Matches(child.Identity) ||
                        child.DefaultPrefix is { Length: > 0 })
                        return null;
                    nested.Add(child);
                    Merge(child.Functions, child.Aliases);
                }
                else
                {
                    var childFunctions = new Dictionary<string, Definition>(Names);
                    var childAliases = new Dictionary<string, string>(Names);
                    if (requirement.HasModuleSpecification || !ReadScriptModule(workspace, pathToChild, childFunctions, childAliases))
                        return null;
                    Merge(childFunctions, childAliases);
                }
            }
            if (manifest.Root is { Length: > 0 } rootName)
            {
                if (ResolvePath(workspace, directory, rootName, scriptModuleOnly: true) is not { } root ||
                    !modulePaths.Add(root) || !ReadScriptModule(workspace, root, definitions, aliases, rootTypes, renameSources, functionLists))
                    return null;
                scriptPath = root;
            }
        }
        else if (!ReadScriptModule(workspace, path, definitions, aliases, rootTypes, renameSources, functionLists)) return null;

        if (manifest?.Functions is { } functionPatterns) KeepMatching(definitions, functionPatterns);
        if (manifest?.Aliases is { } aliasPatterns) KeepMatching(aliases, aliasPatterns);

        var result = new List<Export>();
        var renameScope = scriptPath.EndsWith(".psm1", StringComparison.OrdinalIgnoreCase) &&
            manifest?.Nested.Length is not > 0 && renameSources.Count > 0
            ? new WorkspaceModuleRenameScope(scriptPath, renameSources.ToArray()) { FunctionLists = functionLists.ToArray() } : null;
        var directPaths = renameSources.Select(source => source.SourcePath).ToHashSet(Paths);
        foreach (var (name, definition) in definitions)
        {
            if (!aliases.ContainsKey(name)) result.Add(Project(name, definition));
        }
        foreach (var (name, target) in aliases)
        {
            // An alias is a name binding, not a stored reference to the child AST.
            // It can call a replacement function, or no longer resolve at all.
            if (!aliases.ContainsKey(target) && definitions.TryGetValue(target, out var definition))
                result.Add(Project(name, definition) with { IsAlias = true });
        }
        return new(new(module, path, scriptPath, manifest?.Version ?? new Version(0, 0), manifest?.Guid ?? Guid.Empty),
            result.ToArray(), required.ToArray(), nested.ToArray(), rootTypes.ToArray(), definitions, aliases, manifest?.DefaultPrefix);

        void Merge(IReadOnlyDictionary<string, Definition> functions, IReadOnlyDictionary<string, string> aliasBindings)
        {
            foreach (var (name, definition) in functions) definitions[name] = definition;
            foreach (var (name, target) in aliasBindings) aliases[name] = target;
        }

        Export Project(string name, Definition definition) =>
            new(name, module, Path.GetRelativePath(workspace, definition.Source.SourcePath).Replace(Path.DirectorySeparatorChar, '/'),
                definition.Function, definition.LiteralValues, definition.Source, definition.FromDraft, definition.Offset)
            { RenameScope = directPaths.Contains(definition.Source.SourcePath) ? renameScope : null };
    }

    internal static bool ShadowsLoader(Export export) => IsLoaderBinding(export.Name) || Names.Equals(export.Name, "Import-Module");

    private bool ReadScriptModule(string workspace, string path, Dictionary<string, Definition> definitions,
        Dictionary<string, string> aliases, List<UsingTypeDeclaration>? rootTypes = null,
        List<WorkspaceScriptSnapshot>? renameSources = null, List<WorkspaceModuleExportList>? functionLists = null)
    {
        var sources = new HashSet<string>(Paths);
        var inheritedAliases = aliases.Keys.ToHashSet(Names);
        var localFunctions = new HashSet<string>(Names);
        var localAliases = new HashSet<string>(Names);
        var functionExports = new List<string>();
        var aliasExports = new List<string>();
        var fileLists = new Dictionary<string, (WorkspaceModuleFolderLoad.Snapshot Folder, bool IsArray)>(Names);
        var literalLists = new LiteralExportLists(token);
        var explicitExports = false;
        var literalValues = true;
        var fileNameExports = false;
        if (!ReadScope(path, depth: 0)) return false;
        if (fileNameExports) renameSources?.Clear();

        if (!literalValues)
            foreach (var name in localFunctions) definitions[name] = definitions[name] with { LiteralValues = false };

        if (explicitExports)
        {
            KeepMatching(definitions, functionExports);
            KeepMatching(aliases, aliasExports);
        }
        else
        {
            foreach (var name in localAliases.Where(name => !inheritedAliases.Contains(name))) aliases.Remove(name);
        }
        return true;

        bool ReadScope(string file, int depth, bool fromFolder = false)
        {
            token.ThrowIfCancellationRequested();
            if (depth > MaximumScriptDepth || !sources.Add(file) || ReadSource(file) is not { } source ||
                ParseScript(source.Snapshot.Text, out var tokens, out var errors) is not { EndBlock.Statements.Count: <= 512 } script)
                return false;

            renameSources?.Add(source.Snapshot);
            literalValues &= !DraftFunctionSignature.ShadowsLiteralChoices(script);
            foreach (var statement in script.EndBlock!.Statements)
            {
                token.ThrowIfCancellationRequested();
                if (statement is FunctionDefinitionAst definition &&
                    CommandSignatureContext.GetFunctionNameToken(definition, tokens) is { } nameToken &&
                    CommandSignatureContext.IsDeclarationIn(script.EndBlock, definition, nameToken, tokens, errors,
                        script.Extent.EndOffset, allowFilter: true))
                {
                    if (explicitExports || fromFolder && IsLoaderBinding(definition.Name) || !localFunctions.Add(definition.Name)) return false;
                    definitions[definition.Name] = new(definition, nameToken.Extent.StartOffset, source.Snapshot, source.FromDraft, true);
                    continue;
                }
                if (literalLists.TryRemember(statement, file, fromFolder) || IsLiteralInitializer(statement))
                {
                    var target = (VariableExpressionAst)((AssignmentStatementAst)statement).Left;
                    if (fileLists.ContainsKey(target.VariablePath.UserPath.Split(':')[^1])) return false;
                    continue;
                }
                if (depth == 0 && statement is TypeDefinitionAst type)
                {
                    rootTypes?.Add(new(type, source.Snapshot, tokens, source.FromDraft));
                    continue;
                }
                if (depth == 0 && WorkspaceModuleFolderLoad.ParseListAssignment(statement) is { } assignment)
                {
                    if (fileLists.ContainsKey(assignment.Variable) || ReadFolder(file, assignment.Listing) is not { } folder)
                        return false;
                    literalLists.Forget(assignment.Variable);
                    fileLists.Add(assignment.Variable, (folder, assignment.IsArray));
                    continue;
                }
                if (depth == 0 && WorkspaceModuleFolderLoad.ParseListLoop(statement) is { } loop)
                {
                    if (explicitExports || loop.Variable is { } item && fileLists.ContainsKey(item) ||
                        loop.Command is { } loader && IsShadowed(loader)) return false;
                    if (loop.Variable is { } iteration) literalLists.Forget(iteration);
                    foreach (var list in loop.Lists)
                    {
                        if (!fileLists.TryGetValue(list, out var resolved) || !resolved.IsArray &&
                            (loop.Lists.Length > 1 || loop.Command is not null && resolved.Folder.Files.Length == 0) ||
                            resolved.Folder.Files.Any(child => !ReadScope(child, depth + 1, fromFolder: true)))
                            return false;
                    }
                    if (loop.Command is { } pipelineLoader) LoaderCommands.Add(pipelineLoader);
                    continue;
                }
                if (WorkspaceModuleFolderLoad.Parse(statement) is { } load)
                {
                    if (load.LoopVariable is { } variable && fileLists.ContainsKey(variable) || ReadFolder(file, load) is not { } snapshot)
                        return false;
                    if (load.LoopVariable is { } iteration) literalLists.Forget(iteration);
                    // Unique names and stable loader bindings make the projection independent of provider order.
                    if (snapshot.Files.Any(child => !ReadScope(child, depth + 1, fromFolder: true))) return false;
                    continue;
                }
                if (depth == 0 && statement is PipelineAst { Background: false, PipelineElements:
                    [CommandExpressionAst { Redirections.Count: 0, Expression: var listInput }, CommandAst listExporter] } &&
                    listExporter is { InvocationOperator: TokenKind.Unknown, Redirections.Count: 0 } &&
                    IsCommand(listExporter, "Export-ModuleMember"))
                {
                    var exportName = listExporter.GetCommandName()!;
                    // No input is not evidence that the exporter processed a function name.
                    if (IsShadowed(exportName) || ReadLiteralExports(listInput, functions: true) is not { Length: > 0 } entries ||
                        !ReadExportCommand(listExporter, functionExports, aliasExports, ReadComputedExports, pipedFunctions: true))
                        return false;
                    functionExports.AddRange(entries);
                    LoaderCommands.Add(exportName);
                    explicitExports = true;
                    continue;
                }
                if (depth == 0 && statement is PipelineAst { Background: false, PipelineElements: [var input, CommandAst selector, CommandAst exporter] } &&
                    exporter is { InvocationOperator: TokenKind.Unknown, Redirections.Count: 0 } && IsCommand(exporter, "Export-ModuleMember"))
                {
                    var exportName = exporter.GetCommandName()!;
                    if (IsShadowed(exportName) || WorkspaceModuleFolderLoad.ReadBaseNames(input, selector) is not { } projection ||
                        ResolveFileBaseNames(projection) is not { } names ||
                        !ReadExportCommand(exporter, functionExports, aliasExports, ReadComputedExports, pipedFunctions: true))
                        return false;
                    functionExports.AddRange(names);
                    LoaderCommands.Add(exportName);
                    explicitExports = true;
                    continue;
                }
                if (GetDirectCommand(statement) is not { } command) return false;
                if (command.InvocationOperator == TokenKind.Dot)
                {
                    // Read literal helpers into the same module binding table. Runtime code is never loaded.
                    if (explicitExports || command.CommandElements is not [ExpressionAst helper]) return false;
                    var joined = WorkspaceModuleFolderLoad.ReadJoinedPath(helper);
                    var relative = joined?.Relative ?? (helper is ExpandableStringExpressionAst interpolated
                        ? DotSourcedDefinitionResolver.GetHelperRelativePath(interpolated) : null);
                    if (relative is null || joined is not null &&
                        (!relative.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) || relative.Contains('*') || IsShadowed(joined.Command)) ||
                        DiskSiblingSource.NormalizeLocalPath(Path.Combine(Path.GetDirectoryName(file)!,
                            relative.Replace('/', Path.DirectorySeparatorChar))) is not { } child ||
                        joined is not null && HasPathPatternCharacters(child) ||
                        !IsInside(workspace, child) || !ReadScope(child, depth + 1, fromFolder))
                        return false;
                    if (joined is not null) LoaderCommands.Add(joined.Command);
                    continue;
                }

                var invokedName = command.GetCommandName();
                if (command.InvocationOperator != TokenKind.Unknown || invokedName is null ||
                    definitions.ContainsKey(invokedName) || aliases.ContainsKey(invokedName))
                    return false;
                if (depth == 0 && IsCommand(command, "Export-ModuleMember"))
                {
                    if (!ReadExportCommand(command, functionExports, aliasExports, ReadComputedExports)) return false;
                    LoaderCommands.Add(invokedName);
                    explicitExports = true;
                }
                else if ((IsCommand(command, "Set-Alias") || IsCommand(command, "New-Alias")) &&
                    command.CommandElements is [_, StringConstantExpressionAst name, StringConstantExpressionAst target] &&
                    !explicitExports && IsBare(name.Value) && IsBare(target.Value) &&
                    !(fromFolder && IsLoaderBinding(name.Value)) && localAliases.Add(name.Value))
                {
                    aliases[name.Value] = target.Value;
                    LoaderCommands.Add(invokedName);
                }
                else return false;
            }
            return true;

            string[]? ReadComputedExports(ExpressionAst expression, bool functions)
            {
                if (functions && WorkspaceModuleFolderLoad.ReadBaseNames(expression) is { } projection)
                    return ResolveFileBaseNames(projection);
                return ReadLiteralExports(expression, functions);
            }

            string[]? ReadLiteralExports(ExpressionAst expression, bool functions)
            {
                if (literalLists.Read(expression, file) is not { } list) return null;
                UsesLiteralExportExpressions = true;
                ExportListVariables.UnionWith(list.Variables);
                if (functions) functionLists?.Add(new(list.Literals, list.Sites));
                return list.Literals.Select(literal => literal.Value).ToArray();
            }

            string[]? ResolveFileBaseNames(WorkspaceModuleFolderLoad.BaseNameProjection projection)
            {
                if (projection.Command is { } selector && IsShadowed(selector)) return null;
                var names = new List<string>();
                foreach (var name in projection.Lists)
                {
                    if (!fileLists.TryGetValue(name, out var list) || projection.Lists.Length > 1 && !list.IsArray) return null;
                    foreach (var file in list.Folder.Files)
                    {
                        var baseName = Path.GetFileNameWithoutExtension(file);
                        if (!IsBare(baseName)) return null;
                        names.Add(baseName);
                    }
                }

                if (names.Count == 0) return null;
                if (projection.Command is { } used) LoaderCommands.Add(used);
                UsesFileBaseNames = true;
                fileNameExports = true;
                return names.ToArray();
            }
        }

        WorkspaceModuleFolderLoad.Snapshot? ReadFolder(string file, WorkspaceModuleFolderLoad.Load load)
        {
            if (explicitExports || _folderReads.Count >= MaximumNestedModules || load.Commands.Any(IsShadowed) ||
                DiskSiblingSource.NormalizeLocalPath(Path.Combine(Path.GetDirectoryName(file)!,
                    load.FolderSuffix.Replace('/', Path.DirectorySeparatorChar))) is not { } folder ||
                !load.UsesLiteralPath && HasPathPatternCharacters(folder) || !(Paths.Equals(workspace, folder) || IsInside(workspace, folder)) ||
                WorkspaceModuleFolderLoad.Read(folder, token, load.Recursive) is not { } snapshot)
                return null;

            _folderReads.Add(snapshot);
            LoaderCommands.UnionWith(load.Commands);
            return snapshot;
        }

        bool IsShadowed(string name) => definitions.ContainsKey(name) || aliases.ContainsKey(name) ||
            WorkspaceModuleFolderLoad.AliasTarget(name) is { } target && (definitions.ContainsKey(target) || aliases.ContainsKey(target));
    }

    private static void KeepMatching<T>(Dictionary<string, T> binding, IReadOnlyList<string> patterns)
    {
        foreach (var name in binding.Keys.Where(name => !Matches(name, patterns)).ToArray()) binding.Remove(name);
    }

    private (WorkspaceScriptSnapshot Snapshot, bool FromDraft)? ReadSource(string path)
    {
        if (_reads.Count >= MaximumSourceReads) return null;
        var open = request.OpenScripts.Where(buffer => DiskSiblingSource.NormalizeLocalPath(buffer.SourcePath) is { } resolved &&
            Paths.Equals(path, resolved)).Take(2).ToArray();
        if (open.Length > 0)
        {
            if (open is not [var draft] || draft.Text.Length > DiskSiblingSource.MaximumBytes || !DiskSiblingSource.IsOrdinaryFile(path, token))
                return null;
            if ((_readCharacters += draft.Text.Length) > MaximumSourceCharacters) return null;
            _reads.Add((path, null));
            return (draft, true);
        }
        if (DiskSiblingSource.Read(path, token) is not { } disk) return null;
        if ((_readCharacters += disk.Text.Length) > MaximumSourceCharacters) return null;
        _reads.Add((path, disk.Version));
        return (new(path, disk.Text, 0), false);
    }

    private static Manifest? ReadManifest(string source)
    {
        if (ParseScript(source, out _, out _) is not { EndBlock.Statements: [var only] } ||
            GetExpression(only) is not HashtableAst table) return null;
        string? root = null, defaultPrefix = null;
        string[]? functions = null, aliases = null;
        Requirement[] nested = [], required = [];
        Version? version = null;
        var guid = Guid.Empty;
        var keys = new HashSet<string>(Names);
        foreach (var entry in table.KeyValuePairs)
        {
            if (entry.Item1 is not StringConstantExpressionAst key || !keys.Add(key.Value) ||
                GetExpression(entry.Item2) is not { } value) return null;
            if (Names.Equals(key.Value, "RootModule") || Names.Equals(key.Value, "ModuleToProcess"))
            {
                if (root is not null || value is not StringConstantExpressionAst rootName) return null;
                root = rootName.Value;
            }
            else if (Names.Equals(key.Value, "FunctionsToExport"))
            {
                if (ReadPatterns(value) is not { } names) return null;
                functions = names;
            }
            else if (Names.Equals(key.Value, "AliasesToExport"))
            {
                if (ReadPatterns(value) is not { } names) return null;
                aliases = names;
            }
            else if (Names.Equals(key.Value, "NestedModules"))
            {
                if (ReadRequirements(value) is not { } modules || modules.Any(module => module.Path.Length is <= 0 or > 4096))
                    return null;
                nested = modules;
            }
            else if (Names.Equals(key.Value, "RequiredModules"))
            {
                if (ReadRequirements(value) is not { } requirements) return null;
                required = requirements;
            }
            else if (Names.Equals(key.Value, "ModuleVersion"))
            {
                if (ReadVersion(value) is not { } parsedVersion) return null;
                version = parsedVersion;
            }
            else if (Names.Equals(key.Value, "GUID"))
            {
                if (value is not StringConstantExpressionAst literal || !Guid.TryParse(literal.Value, out guid)) return null;
            }
            else if (Names.Equals(key.Value, "DefaultCommandPrefix"))
            {
                if (value is not StringConstantExpressionAst prefix || !IsLiteralPrefix(prefix.Value)) return null;
                defaultPrefix = prefix.Value;
            }
            else if (IsDependencyKey(key.Value))
            {
                if (ReadPatterns(value) is not { Length: 0 }) return null;
            }
            else if (!IsLiteralData(value)) return null;
        }
        return version is null || string.IsNullOrEmpty(root) && nested.Length == 0 && required.Length == 0
            ? null : new(root, nested, functions, aliases, required, version, guid, defaultPrefix);
    }

    private static bool IsDependencyKey(string key) => new[] { "RequiredAssemblies",
        "ScriptsToProcess", "TypesToProcess", "FormatsToProcess", "ModuleList" }.Contains(key, Names);

    private static bool IsLiteralData(ExpressionAst value) => value switch
    {
        ConstantExpressionAst => true,
        HashtableAst table => table.KeyValuePairs.All(pair => pair.Item1 is StringConstantExpressionAst &&
            GetExpression(pair.Item2) is { } item && IsLiteralData(item)),
        ArrayLiteralAst items => items.Elements.All(IsLiteralData),
        ArrayExpressionAst array => array.SubExpression.Statements.All(statement =>
            GetExpression(statement) is { } item && IsLiteralData(item)),
        VariableExpressionAst { VariablePath.IsUnqualified: true } variable =>
            new[] { "true", "false", "null" }.Contains(variable.VariablePath.UserPath, Names),
        _ => false
    };

    private static bool ReadExportCommand(CommandAst command, List<string> functions, List<string> aliases,
        Func<ExpressionAst, bool, string[]?> readComputed, bool pipedFunctions = false)
    {
        var args = command.CommandElements;
        var flags = new HashSet<string>(Names);
        for (var index = 1; index < args.Count; index += 2)
        {
            if (index + 1 == args.Count || args[index] is not CommandParameterAst { Argument: null } flag ||
                args[index + 1] is not ExpressionAst value || !flags.Add(flag.ParameterName)) return false;
            if (!pipedFunctions && Names.Equals(flag.ParameterName, "Function") &&
                (ReadPatterns(value) ?? readComputed(value, true)) is { } functionsToAdd)
                functions.AddRange(functionsToAdd);
            else if (Names.Equals(flag.ParameterName, "Alias") &&
                (ReadPatterns(value) ?? readComputed(value, false)) is { } aliasesToAdd)
                aliases.AddRange(aliasesToAdd);
            else return false;
        }
        return true;
    }

    private static string[]? ReadPatterns(ExpressionAst value) => ReadLiterals(value, IsExportPattern, 512);

    private static bool IsExportPattern(string name) => name.Length is > 0 and <= 128 &&
        name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '*' or '?');

    private static string[]? ReadLiterals(ExpressionAst value, Func<string, bool> accept, int maximum)
    {
        var values = new List<string>();
        return Read(value) ? values.ToArray() : null;

        bool Read(ExpressionAst item)
        {
            if (item is StringConstantExpressionAst literal && values.Count < maximum && accept(literal.Value))
            {
                values.Add(literal.Value);
                return true;
            }
            return item is ArrayLiteralAst list && list.Elements.All(Read) ||
                item is ArrayExpressionAst { SubExpression: { Traps: null or { Count: 0 } } body } &&
                    body.Statements.All(statement => GetExpression(statement) is { } expression && Read(expression));
        }
    }

    private static bool Matches(string name, IEnumerable<string> patterns) => patterns.Any(pattern =>
        WildcardPattern.Get(pattern, WildcardOptions.IgnoreCase | WildcardOptions.CultureInvariant).IsMatch(name));

    private static bool IsBare(string name) => CommandSignatureContext.IsBareName(name);

    internal static CommandAst? GetDirectCommand(StatementAst statement) =>
        statement is PipelineAst { Background: false, PipelineElements: [CommandAst { Redirections.Count: 0 } command] } ? command : null;

    private static ExpressionAst? GetExpression(StatementAst statement) =>
        statement is PipelineAst { Background: false, PipelineElements: [CommandExpressionAst { Redirections.Count: 0 } expression] }
            ? expression.Expression : null;

    internal static bool IsLiteralInitializer(StatementAst statement) => statement is AssignmentStatementAst
    {
        Operator: TokenKind.Equals,
        Left: VariableExpressionAst variable,
        Right: CommandExpressionAst { Redirections.Count: 0 } expression
    } && (variable.VariablePath.IsUnqualified || variable.VariablePath.IsScript) &&
        variable.VariablePath.UserPath.Split(':')[^1] is { } name &&
        !Names.Equals(name, "PSScriptRoot") && !Names.Equals(name, "PSDefaultParameterValues") &&
        IsLiteralData(expression.Expression);

    private static bool IsLoaderBinding(string name) => Names.Equals(name, WorkspaceModuleFolderLoad.Enumerate) ||
        Names.Equals(name, WorkspaceModuleFolderLoad.ForEachItem) || Names.Equals(name, WorkspaceModuleFolderLoad.JoinPath) ||
        Names.Equals(name, WorkspaceModuleFolderLoad.Select) || WorkspaceModuleFolderLoad.AliasTarget(name) is not null ||
        Names.Equals(name, "Export-ModuleMember") ||
        Names.Equals(name, "Set-Alias") || Names.Equals(name, "New-Alias");

    private static bool IsCommand(CommandAst command, string name) =>
        command.CommandElements[0] is StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } literal &&
        literal.Value == literal.Extent.Text &&
        (Names.Equals(name, literal.Value) ||
            Names.Equals($"Microsoft.PowerShell.{(name == "Export-ModuleMember" ? "Core" : "Utility")}\\{name}", literal.Value));

    private static ScriptBlockAst? ParseScript(string text, out Token[] tokens, out ParseError[] errors) =>
        PowerShellScriptParseService.ParseGuardedEditorSource(text, out tokens, out errors) is
        {
            UsingStatements.Count: 0, Attributes.Count: 0, ParamBlock: null, BeginBlock: null,
            ProcessBlock: null, CleanBlock: null, DynamicParamBlock: null,
            EndBlock: { Unnamed: true, Traps: null or { Count: 0 } }
        } script && errors.Length == 0 ? script : null;
}
