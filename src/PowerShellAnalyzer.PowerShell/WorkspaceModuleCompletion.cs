using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class WorkspaceModuleCompletion
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private const string ImportCommand = "Import-Module";
    private const string QualifiedImportCommand = "Microsoft.PowerShell.Core\\Import-Module";
    private const int MaxImports = 12;
    internal sealed record Preamble(string Text, IReadOnlyList<WorkspaceModuleExports.Requirement> Imports, int End,
        WorkspaceScriptModuleRequirements.Scan? Requirements = null)
    {
        internal bool UsesVerifiedTypeRoute => Imports.Any(module => module.IsName || module.HasModuleSpecification);
    }

    internal sealed record RequirementContext(string? Directory, string? ModulePath, Func<ModuleBindings, CancellationToken, Task<bool>> ConfirmAsync);

    internal static Preamble? MaskForCommandCompletion(string source, int caret)
    {
        if (MaskWorkspacePreamble(source) is not { } preamble || caret <= preamble.End || caret > source.Length ||
            preamble.Requirements?.Directives.Any(span => caret >= span.Start && caret <= span.End) == true ||
            PowerShellScriptParseService.ParseGuardedEditorSource(preamble.Text, out var tokens, out _) is not { } script)
            return null;

        // Keep named declarations inert even when the active slot is a native member or type.
        if (preamble.UsesVerifiedTypeRoute || preamble.Requirements?.Modules.Any(module => module.IsName) == true)
            return preamble;

        // Retain the existing native path-based type and member completion routes.
        if (EditorDraftCompletion.FindSlot(preamble.Text, caret, script, tokens) is
                { Kind: EditorDraftCompletion.SlotKind.CommandName or EditorDraftCompletion.SlotKind.ParameterName } ||
            FindQualifiedSlot(preamble.Text, caret, script) is not null)
            return preamble;

        return FindValueCommand(preamble.Text, caret, script) is
                { CommandElements: [StringConstantExpressionAst name, ..] } command &&
            DotSourcedLiteralValues.FindValueSite(preamble.Text, caret, script, tokens, command, name, []) is not null
            ? preamble : null;
    }

    internal static Preamble? MaskWorkspacePreamble(string source)
    {
        var preamble = MaskLocalUsingPreamble(source);
        return WorkspaceScriptModuleRequirements.Read(preamble?.Text ?? source) is not { } requirements ? preamble :
            new(requirements.Masked, preamble?.Imports ?? [], preamble?.End ?? -1, requirements);
    }

    internal static Preamble? MaskLocalUsingPreamble(string source)
    {
        if (SyntaxOnlyDependencyPreamble.ReadUsingPreamble(source) is not { } preamble) return null;
        var modules = new List<WorkspaceModuleExports.Requirement>();
        foreach (var dependency in preamble.Dependencies)
        {
            if (dependency.Module is not { } module || WorkspaceModuleExports.ReadRequirements(module) is not [var specification] ||
                !specification.IsName && !specification.IsExplicitScriptFile) return null;
            modules.Add(specification);
        }
        return new(preamble.Text, modules, preamble.End);
    }

    public static CompletionItem[] Append(WorkspaceCompletionRequest request, string source, Preamble? preamble,
        CompletionItem[] baseline, Func<string, bool> hasLiveCommand, Func<ModuleBindings, bool> confirmBindings, CancellationToken token,
        RequirementContext? requirements = null) => CompleteCore(request, source, preamble, baseline, hasLiveCommand, confirmBindings,
            token, requirements, namedOnly: false, out _, out _);

    internal static CompletionItem[]? CompleteVerified(WorkspaceCompletionRequest request, string source, Preamble? preamble,
        Func<string, bool> hasLiveCommand, Func<ModuleBindings, bool> confirmBindings, Func<string, int, CompletionItem[]> complete,
        CancellationToken token, RequirementContext requirements)
    {
        if (!MightImportWorkspaceModule(request.Caller.Text)) return null;
        var rows = CompleteCore(request, source, preamble, [], hasLiveCommand, confirmBindings, token, requirements,
            namedOnly: true, out var namedMatch, out var unqualifiedSlot);
        if (!namedMatch) return null;
        if (unqualifiedSlot is not { } slot || rows.Any(row => Names.Equals(row.CompletionText, slot.Prefix))) return rows;

        // A plain prefix can still offer the ordinary command palette. The SDK gets only the
        // prefix, not a qualified command or a document containing module directives.
        var names = rows.Select(row => row.CompletionText).ToHashSet(Names);
        return [.. rows, .. complete(slot.Prefix, slot.Prefix.Length)
            .Where(row => row.Kind == CompletionKind.Command && row.ReplacementIndex == 0 && row.ReplacementLength == slot.Prefix.Length &&
                names.Add(row.CompletionText))
            .Select(row => row with { ReplacementIndex = slot.Extent.StartOffset, ReplacementLength = slot.Extent.EndOffset - slot.Extent.StartOffset })];
    }

    private static CompletionItem[] CompleteCore(WorkspaceCompletionRequest request, string source, Preamble? preamble,
        CompletionItem[] baseline, Func<string, bool> hasLiveCommand, Func<ModuleBindings, bool> confirmBindings, CancellationToken token,
        RequirementContext? requirements, bool namedOnly, out bool namedMatch, out EditorDraftCompletion.CompletionSlot? unqualifiedSlot)
    {
        namedMatch = false;
        unqualifiedSlot = null;
        var caret = request.CaretOffset;
        if (ParseCaller(request, source, preamble, token) is not { } caller)
            return baseline;

        var slot = EditorDraftCompletion.FindSlot(source, caret, caller.Script, caller.Tokens) ?? FindQualifiedSlot(source, caret, caller.Script);
        if (slot is { Kind: EditorDraftCompletion.SlotKind.CommandArgument }) slot = null;
        var invocation = slot?.Command ?? FindValueCommand(source, caret, caller.Script);
        if (slot is not null && !EditorDraftCompletion.HasCompatibleSpan(slot, baseline) ||
            invocation is null || GetName(invocation) is not { } name)
            return baseline;
        var value = slot is null ? DotSourcedLiteralValues.FindValueSite(source, caret, caller.Script, caller.Tokens, invocation, name, baseline) : null;
        if (slot is null && value is null ||
            slot?.Kind != EditorDraftCompletion.SlotKind.CommandName && EditorDraftScope.HasUncertainParameters(invocation) ||
            ReadImports(request, caller, invocation, preamble, token, requirements) is not { } imports ||
            namedOnly && !imports.UsesVerifiedCompletion || !confirmBindings(imports.NativeBindings))
            return baseline;

        var commandSlot = slot?.Kind == EditorDraftCompletion.SlotKind.CommandName;
        var qualified = (commandSlot ? slot!.Prefix : name.Value).Contains('\\');
        string EffectiveName(WorkspaceModuleExports.Export export) => qualified ? $"{export.Module}\\{export.Name}" : export.Name;
        var seen = baseline.Select(row => row.CompletionText).ToHashSet(Names);
        var additions = new List<(CompletionItem Item, string? PendingCommand)>();
        var matched = false;
        var liveMatch = false;
        foreach (var group in imports.Exports.Where(export => !qualified || export.CanQualify).GroupBy(EffectiveName, Names))
        {
            if (group.Take(2).ToArray() is not [var export] || !(slot?.Matches(group.Key) ?? Names.Equals(name.Value, group.Key)) ||
                imports.LocalNames.Contains(group.Key) || seen.Contains(group.Key))
                continue;
            if (hasLiveCommand(group.Key))
            {
                liveMatch = true;
                continue;
            }

            matched = true;
            var pendingCommand = RequiresCommandRecheck(imports, export) ? group.Key : null;
            if (commandSlot)
                Add(group.Key, group.Key, $"Exported by {export.Module} ({export.RelativePath})", CompletionKind.Command, pendingCommand);
            else if (slot is not null)
            {
                foreach (var parameter in EditorDraftCompletion.MatchDeclaredParameters(export.Function, slot, token,
                    allowLiteralValidateSet: export.LiteralValues))
                    Add("-" + parameter, parameter, $"Declared parameter of {group.Key} in {export.RelativePath}", CompletionKind.ParameterName,
                        pendingCommand);
            }
            else if (value is not null && export.LiteralValues)
                additions.AddRange(DotSourcedLiteralValues.ProjectValues(invocation, value, export.Function, export.RelativePath, baseline, token)
                    .Select(item => (item, pendingCommand)));
        }

        // Do not let native qualified completion auto-load an unprefixed copy for a name this import does not expose.
        var qualifier = qualified ? (commandSlot ? slot!.Prefix : name.Value).Split('\\')[0] : null;
        var ownsQualifiedPrefix = namedOnly && !liveMatch && qualifier is not null &&
            imports.Exports.Any(export => export.IsPrefixed && Names.Equals(qualifier, export.Module));
        if (!matched && !ownsQualifiedPrefix || !namedOnly && additions.Count == 0 || !imports.Reader.IsCurrent())
            return baseline;

        namedMatch = namedOnly;
        if (namedOnly && commandSlot && !qualified) unqualifiedSlot = slot;
        var files = imports.Reader.CreateWitness();
        return [.. baseline, .. additions.Select(entry => entry.Item with
        {
            SourceDiskWitness = CreateWitness(imports, requirements, entry.PendingCommand, files)
        })];

        void Add(string text, string label, string detail, CompletionKind kind, string? pendingCommand)
        {
            if (seen.Add(text))
                additions.Add((new(text, label, detail, slot!.Extent.StartOffset,
                    slot.Extent.EndOffset - slot.Extent.StartOffset, kind), pendingCommand));
        }
    }

    private static bool OwnsQualifiedVersionedSlot(Preamble? preamble, string invocation)
    {
        var separator = invocation.IndexOf('\\');
        if (separator <= 0 || preamble is null) return false;
        var qualifier = invocation[..separator];
        return preamble.Imports.Any(module => module.HasModuleSpecification && Names.Equals(qualifier, module.IsName ? module.Path :
            Path.GetFileNameWithoutExtension(module.Path.Replace('\\', '/'))));
    }

    internal static bool BlocksQualifiedNativeFallback(Preamble? preamble, int caret)
    {
        // A qualified SDK query can auto-load a different installed version.
        if (preamble is not { UsesVerifiedTypeRoute: true } || !preamble.Imports.Any(module => module.HasModuleSpecification) ||
            PowerShellScriptParseService.ParseGuardedEditorSource(preamble.Text, out _, out _) is not { } script) return false;
        var command = FindQualifiedSlot(preamble.Text, caret, script)?.Command ?? FindValueCommand(preamble.Text, caret, script);
        return command is not null && GetName(command) is { } name && OwnsQualifiedVersionedSlot(preamble, name.Value);
    }

    internal static BoundExport? Resolve(WorkspaceCompletionRequest request, string source, Preamble? preamble,
        CommandSignatureContext? context, CancellationToken token, RequirementContext? requirements = null,
        bool resultProducer = false)
    {
        if (ParseCaller(request, source, preamble, token) is not { } caller)
            return null;

        var invocation = caller.Script.Find(node => node is CommandAst command && GetName(command) is { } word &&
            (context is null ? word.Extent.StartOffset <= request.CaretOffset && request.CaretOffset <= word.Extent.EndOffset :
                command.Extent.StartOffset == context.Command.Extent.StartOffset &&
                command.Extent.EndOffset == context.Command.Extent.EndOffset &&
                Names.Equals(context.InvocationName, word.Value)), true) as CommandAst;
        if (invocation is null || GetName(invocation) is not { } name || !CommandSignatureContext.IsCommandName(name.Value) ||
            context is not null && EditorDraftScope.HasUncertainParameters(invocation) ||
            ReadImports(request, caller, invocation, preamble, token, requirements, resultProducer) is not { } scope ||
            scope.LocalNames.Contains(name.Value))
            return null;
        var qualified = name.Value.Contains('\\');
        return scope.Exports.Where(export => (!qualified || export.CanQualify) &&
                Names.Equals(name.Value, qualified ? $"{export.Module}\\{export.Name}" : export.Name))
            .Take(2).ToArray() is [var match] && scope.Reader.IsCurrent()
            ? new(name.Value, match, scope.NativeBindings,
                CreateWitness(scope, requirements, RequiresCommandRecheck(scope, match) ? name.Value : null),
                resultProducer ? scope.Exports.Select(export => export.Name).ToHashSet(Names) : null) : null;
    }

    internal sealed record ModuleBindings(IReadOnlyList<string> Commands, bool UsesFileBaseNames,
        IReadOnlyList<WorkspaceModuleExports.ModuleIdentity> DependencyGraph, string? RequiredDirectory, string? NamedModulePath,
        IReadOnlyList<ModuleTypeBinding>? TypeBindings = null, bool HasRelativeImport = false, string? PendingCommand = null,
        IReadOnlyList<string>? DirectCallers = null, IReadOnlyList<VariablePath>? PathVariables = null,
        IReadOnlyList<string>? ExportListVariables = null);

    internal sealed record ModuleTypeBinding(string ModulePath, IReadOnlyDictionary<string, string> Declarations);

    private static IDefinitionDiskWitness CreateWitness(ImportScope scope, RequirementContext? context, string? pendingCommand = null,
        IDefinitionDiskWitness? files = null)
    {
        files ??= scope.Reader.CreateWitness();
        return scope.NeedsNativeRecheck && context is not null
            ? new RequirementWitness(files, scope.NativeBindings with { PendingCommand = pendingCommand }, context.ConfirmAsync) : files;
    }

    internal static IDefinitionDiskWitness WitnessNativeBindings(WorkspaceModuleExports reader, ModuleBindings bindings,
        RequirementContext context) => new RequirementWitness(reader.CreateWitness(), bindings, context.ConfirmAsync);

    private sealed record RequirementWitness(IDefinitionDiskWitness Files, ModuleBindings Bindings,
        Func<ModuleBindings, CancellationToken, Task<bool>> ConfirmAsync) : IDefinitionDiskWitness
    {
        public async Task<bool> IsCurrentAsync(CancellationToken cancellationToken) =>
            await Files.IsCurrentAsync(cancellationToken).ConfigureAwait(false) &&
            (!Bindings.HasRelativeImport || Bindings.RequiredDirectory is { } directory &&
                await Task.Run(() => DiskSiblingSource.ReadDirectoryStamp(directory, cancellationToken) is not null,
                    cancellationToken).ConfigureAwait(false)) &&
            await ConfirmAsync(Bindings, cancellationToken).ConfigureAwait(false);
    }

    internal sealed record BoundExport(string InvocationName, WorkspaceModuleExports.Export Export,
        ModuleBindings NativeBindings, IDefinitionDiskWitness Witness, IReadOnlySet<string>? PossibleShadows);

    private sealed record Caller(string Workspace, string Path, ScriptBlockAst Script, Token[] Tokens, ParseError[] Errors);
    private sealed record ImportScope(WorkspaceModuleExports Reader, IReadOnlyList<WorkspaceModuleExports.Export> Exports,
        IReadOnlySet<string> LocalNames, ModuleBindings NativeBindings, bool NeedsNativeRecheck, bool UsesVerifiedCompletion);

    private static bool RequiresCommandRecheck(ImportScope scope, WorkspaceModuleExports.Export export) =>
        export.IsPrefixed || scope.NativeBindings.DirectCallers is { Count: > 0 };

    private static Caller? ParseCaller(WorkspaceCompletionRequest request, string source, Preamble? preamble, CancellationToken token)
    {
        var caret = request.CaretOffset;
        if ((uint)caret > (uint)source.Length || source.Length > DiskSiblingSource.MaximumBytes ||
            preamble is null && !source.Contains(ImportCommand, StringComparison.OrdinalIgnoreCase) ||
            preamble is not null && caret <= preamble.End ||
            DiskSiblingSource.NormalizeLocalPath(request.WorkspaceRoot) is not { } workspace ||
            DiskSiblingSource.NormalizeLocalPath(request.Caller.SourcePath) is not { } caller ||
            !WorkspaceModuleExports.IsInside(workspace, caller) ||
            PowerShellScriptParseService.ParseGuardedEditorSource(source, out var tokens, out var errors) is not
            {
                Attributes.Count: 0, DynamicParamBlock: null
            } script || errors.Length != 0 || script.UsingStatements.Any(statement => statement.UsingStatementKind != UsingStatementKind.Namespace) ||
            script.ParamBlock is { } parameters && (parameters.Parameters.Any(IsUnsafeCallerParameter) ||
                DraftFunctionSignature.Read(script, null, token) is null))
            return null;
        return new(workspace, caller, script, tokens, errors);
    }

    private static StringConstantExpressionAst? GetName(CommandAst command) =>
        command.CommandElements[0] is StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } name &&
            name.Value == name.Extent.Text && IsCommandSpelling(name.Value) ? name : null;

    private static ImportScope? ReadImports(WorkspaceCompletionRequest request, Caller caller, CommandAst invocation,
        Preamble? preamble, CancellationToken token, RequirementContext? context, bool resultProducer = false)
    {
        var (workspace, callerPath, script, tokens, errors) = caller;
        if (invocation is not { InvocationOperator: TokenKind.Unknown, Parent: PipelineAst active } ||
            EditorDraftScope.FindInvocationBody(script, invocation, tokens, errors, allowNamedBlocks: true) is not { } body ||
            (EditorDraftScope.FindStraightLineCommandStatement(active, body.Block) ??
                (resultProducer ? SourceOutputCompletion.FindProducerStatement(active, body.Block) : null)) is not { } use ||
            body.Block.Traps is { Count: > 0 } ||
            !body.Block.Unnamed && body.Block.BlockKind is not (TokenKind.Begin or TokenKind.Process or TokenKind.End) ||
            active.PipelineElements.TakeWhile(element => !ReferenceEquals(element, invocation)).Any(element => !IsSupportedPipelineInput(element)) ||
            !ReferenceEquals(body.Scope, script) && (body.Scope.Parent is not FunctionDefinitionAst owner ||
                (body.Scope.ParamBlock?.Parameters ?? owner.Parameters)?.Any(IsUnsafeCallerParameter) == true ||
                DraftFunctionSignature.Read(body.Scope, owner.Parameters, token) is null))
            return null;

        var directory = Path.GetDirectoryName(callerPath)!;
        var imports = new List<(string Path, string? Prefix)>();
        var namedImports = new List<(WorkspaceModuleExports.Requirement Requirement, string? Prefix)>();
        IReadOnlyList<WorkspaceModuleExports.Requirement> usingImports = preamble?.Imports ?? [];
        if (usingImports.Count > MaxImports || usingImports.Any(module => module.IsName) && context?.ModulePath is null) return null;
        var inheritsUsing = usingImports.Count > 0 && !ReferenceEquals(body.Scope, script);
        var hasVersionedUsing = usingImports.Any(module => module.HasModuleSpecification);
        var importers = new HashSet<string>(Names);
        var localNames = new HashSet<string>(Names);
        var directCallers = new HashSet<string>(Names);
        var pathVariables = new Dictionary<string, VariablePath>(Names);
        var required = preamble?.Requirements?.Modules ?? [];
        var hasRequirements = required.Length > 0;
        var needsDirectory = required.Any(module => module.UsesCurrentDirectory) || usingImports.Any(module => module.UsingUsesCurrentDirectory);
        var requiredDirectory = needsDirectory ? context?.Directory : null;
        var hasRelativeImport = false;
        var hasJoinedImport = false;
        if (requiredDirectory is null && needsDirectory) return null;
        var inheritsImport = false;
        if (!ReferenceEquals(body.Scope, script) && context is not null &&
            request.Caller.Text.Contains(ImportCommand, StringComparison.OrdinalIgnoreCase))
        {
            inheritsImport = VerifyEnclosingScope(body.Scope, allowImports: true) &&
                (imports.Count != 0 || namedImports.Count != 0);
            if (!inheritsImport)
            {
                imports.Clear();
                namedImports.Clear();
                importers.Clear();
                directCallers.Clear();
                localNames.Clear();
                pathVariables.Clear();
                hasRelativeImport = hasJoinedImport = false;
            }
        }
        if ((hasRequirements || inheritsUsing) &&
            (context is null || !inheritsImport && !VerifyEnclosingScope(body.Scope, allowImports: false))) return null;

        var phase = body.Block.BlockKind;
        if (!body.Block.Unnamed)
        {
            // begin runs before the call in process/end, but process may never run.
            // Prior process iterations cannot be evidence of a guaranteed import.
            if (phase is TokenKind.Process or TokenKind.End && !ScanBlock(body.Scope.BeginBlock, null, allowImport: true) ||
                phase == TokenKind.End && !ScanBlock(body.Scope.ProcessBlock, null, allowImport: false) ||
                phase == TokenKind.Process && active.Find(node => !ReferenceEquals(node, invocation) &&
                    (EditorDraftScope.ChangesCommandBindings(node) || node is ScriptBlockExpressionAst ||
                     node is CommandAst { InvocationOperator: TokenKind.Dot or TokenKind.Ampersand }), true) is not null)
                return null;
        }
        if (!ScanBlock(body.Block, use, allowImport: body.Block.Unnamed || phase != TokenKind.Process,
                repeat: !body.Block.Unnamed && phase == TokenKind.Process) ||
            imports.Count == 0 && namedImports.Count == 0 && usingImports.Count == 0 && !hasRequirements || !DiskSiblingSource.IsOrdinaryFile(callerPath, token))
            return null;

        var reader = new WorkspaceModuleExports(request, token, context?.ModulePath);
        var exports = new List<WorkspaceModuleExports.Export>();
        foreach (var requirement in usingImports.Distinct())
        {
            var usingDirectory = requirement.UsingUsesCurrentDirectory ? requiredDirectory : directory;
            if (reader.ReadScriptRequirement(workspace, usingDirectory, requirement) is not { } members) return null;
            exports.AddRange(members);
        }
        foreach (var (requirement, prefix) in required.Select(requirement => (requirement, (string?)null)).Concat(namedImports).Distinct())
        {
            if (reader.ReadScriptRequirement(workspace, requiredDirectory, requirement, prefix) is not { } members) return null;
            exports.AddRange(members);
        }
        foreach (var group in imports.GroupBy(import => import.Path, OperatingSystem.IsWindows() ? Names : StringComparer.Ordinal))
        {
            if (group.Select(import => import.Prefix).Distinct(Names).Take(2).ToArray() is not [var prefix] ||
                reader.Read(workspace, group.Key, prefix) is not { } members) return null;
            exports.AddRange(members);
        }
        if (reader.LoaderCommands.Any(name => localNames.Contains(name) ||
                WorkspaceModuleFolderLoad.AliasTarget(name) is { } target && localNames.Contains(target))) return null;
        var hasPathAssignment = pathVariables.Count > 0;
        var graph = reader.GetDependencyGraph(hasRequirements || inheritsUsing || inheritsImport || hasRelativeImport || hasJoinedImport || hasPathAssignment ||
            hasVersionedUsing || reader.UsesCommandPrefixes || reader.UsesLiteralExportExpressions);
        if (graph.Count != 0 && (graph.Select(node => node.Name).Distinct(Names).Count() != graph.Count ||
            exports.Any(export => WorkspaceModuleExports.ShadowsLoader(export) || directCallers.Contains(export.Name)))) return null;
        importers.UnionWith(reader.LoaderCommands);
        var useVerifiedCompletion = inheritsUsing || inheritsImport || hasRelativeImport || hasJoinedImport || hasPathAssignment || hasVersionedUsing ||
            reader.UsedNamedLookup || reader.UsesNestedManifests || reader.UsesCommandPrefixes || reader.UsesLiteralExportExpressions;
        var usesFolderBindings = importers.Select(WorkspaceModuleFolderLoad.NativeName).Any(native =>
            (Names.Equals(native, WorkspaceModuleFolderLoad.JoinPath) || Names.Equals(native, WorkspaceModuleFolderLoad.Enumerate)));
        return new(reader, exports.Distinct().ToArray(), localNames,
            new(importers.ToArray(), reader.UsesFileBaseNames, graph, hasRelativeImport ? context?.Directory : requiredDirectory,
                reader.UsedNamedLookup ? context?.ModulePath : null, HasRelativeImport: hasRelativeImport,
                DirectCallers: inheritsImport ? directCallers.ToArray() : null,
                PathVariables: hasPathAssignment ? pathVariables.Values.ToArray() : null,
                ExportListVariables: reader.ExportListVariables.ToArray()),
            hasRequirements || useVerifiedCompletion || usesFolderBindings, useVerifiedCompletion);

        bool VerifyEnclosingScope(ScriptBlockAst scope, bool allowImports)
        {
            // Follow enclosing calls in execution order, not declaration order inside the draft.
            var chain = new Stack<(NamedBlockAst Block, FunctionDefinitionAst Function)>();
            for (var current = scope; !ReferenceEquals(current, script);)
            {
                if (current.Parent is not FunctionDefinitionAst { Parent: NamedBlockAst { Unnamed: true,
                    Traps: null or { Count: 0 }, Parent: ScriptBlockAst enclosing } block } function ||
                    (current.ParamBlock?.Parameters ?? function.Parameters)?.Any(IsUnsafeCallerParameter) == true ||
                    DraftFunctionSignature.Read(function, token) is null) return false;
                chain.Push((block, function));
                current = enclosing;
            }

            foreach (var (block, function) in chain)
            {
                var reached = false;
                var invoked = false;
                foreach (var statement in block.Statements)
                {
                    token.ThrowIfCancellationRequested();
                    if (ReferenceEquals(statement, function)) reached = true;
                    if (WorkspaceModuleExports.IsLiteralInitializer(statement) ||
                        allowImports && !invoked && TryScanPathInitializer(statement)) continue;
                    if (statement is FunctionDefinitionAst declaration && CommandSignatureContext.IsDeclarationIn(block, declaration,
                            CommandSignatureContext.GetFunctionNameToken(declaration, tokens), tokens, errors, block.Extent.EndOffset, allowFilter: true))
                    {
                        if (!localNames.Add(declaration.Name)) return false;
                        continue;
                    }
                    if (reached && !invoked && WorkspaceModuleExports.GetDirectCommand(statement) is
                        { InvocationOperator: TokenKind.Unknown } call && GetName(call) is { } name &&
                        Names.Equals(name.Value, function.Name) &&
                        (call.CommandElements.Count == 1 || allowImports && call.CommandElements.Skip(1).All(IsLiteralCallerArgument)))
                    {
                        if (allowImports && !directCallers.Add(function.Name)) return false;
                        invoked = true;
                        continue;
                    }
                    if (allowImports && !invoked && TryScanImport(statement, block)) continue;
                    return false;
                }
                if (allowImports && !invoked) return false;
            }
            return true;
        }

        bool ScanBlock(NamedBlockAst? block, StatementAst? call, bool allowImport, bool repeat = false)
        {
            if (block is null) return call is null;
            if (block.Traps is { Count: > 0 }) return false;
            var reached = false;
            var cutoff = call is null || repeat ? block.Extent.EndOffset : call.Extent.StartOffset;
            foreach (var statement in block.Statements)
            {
                token.ThrowIfCancellationRequested();
                if (ReferenceEquals(statement, call))
                {
                    if (!repeat) return true;
                    reached = true;
                    continue;
                }
                if (WorkspaceModuleExports.IsLiteralInitializer(statement) ||
                    allowImport && !repeat && TryScanPathInitializer(statement) ||
                    call is not null && SplatKeyCompletion.IsVerifiedSourceInitializer(statement, invocation) ||
                    !block.Unnamed && statement is PipelineAst { PipelineElements: [
                        CommandExpressionAst { Redirections.Count: 0,
                            Expression: VariableExpressionAst { VariablePath.IsUnqualified: true } or ConstantExpressionAst }] })
                    continue;
                if (statement is FunctionDefinitionAst definition && CommandSignatureContext.IsDeclarationIn(block, definition,
                    CommandSignatureContext.GetFunctionNameToken(definition, tokens), tokens, errors, cutoff, allowFilter: true))
                {
                    localNames.Add(definition.Name);
                    continue;
                }
                if (!allowImport || !TryScanImport(statement, block)) return false;
            }
            return call is null || reached;
        }

        bool TryScanImport(StatementAst statement, NamedBlockAst block)
        {
            if (WorkspaceModuleExports.GetDirectCommand(statement) is not { InvocationOperator: TokenKind.Unknown } import ||
                GetName(import) is not { } importer ||
                !Names.Equals(importer.Value, ImportCommand) && !Names.Equals(importer.Value, QualifiedImportCommand) ||
                Names.Equals(importer.Value, ImportCommand) && (localNames.Contains(ImportCommand) ||
                    !ReferenceEquals(body.Scope, script) && script.Find(node => node is FunctionDefinitionAst fn &&
                        Names.Equals(CommandSignatureContext.UnqualifiedName(fn), ImportCommand), true) is not null) ||
                !TryAddImportStatement(import, block)) return false;
            importers.Add(importer.Value);
            return true;
        }

        bool TryScanPathInitializer(StatementAst statement)
        {
            if (context is null || ReadModulePathInitializer(statement) is not { } initializer ||
                initializer.CurrentDirectoryRelative ||
                initializer.Join is { } joined && !VerifyJoin(joined)) return false;

            pathVariables.TryAdd(initializer.Variable.UserPath, initializer.Variable);
            return true;
        }

        bool TryAddImportStatement(CommandAst import, NamedBlockAst block)
        {
            if (ReadImportArguments(import) is not { } arguments) return false;
            var atScriptScope = ReferenceEquals(block.Parent, script);
            if (!arguments.FullyQualified)
            {
                if (arguments.Name is VariableExpressionAst variable && context is not null &&
                    FindModulePathInitializer(import, block, variable) is { } initializer)
                {
                    var added = initializer.Join is { } join ? TryAddJoinedImport(join, arguments.Prefix) :
                        initializer.CurrentDirectoryRelative ? atScriptScope && TryAddCurrentDirectoryImport(initializer.Relative, arguments.Prefix) :
                        TryAddImport(initializer.Relative, arguments.Prefix);
                    if (added) pathVariables.TryAdd(initializer.Variable.UserPath, initializer.Variable);
                    return added;
                }
                if (WorkspaceModuleFolderLoad.ReadJoinedPath(arguments.Name) is { } joined && IsModulePath(joined.Relative))
                    return TryAddJoinedImport(joined, arguments.Prefix);
                if (GetRelativeImport(arguments.Name) is { } path) return TryAddImport(path, arguments.Prefix);
                if (arguments.Name is StringConstantExpressionAst literal && WorkspaceScriptInvocation.IsOrdinaryPathLiteral(literal) &&
                    WorkspaceRelativePath.IsExplicit(literal.Value) && IsModulePath(literal.Value))
                    return atScriptScope && TryAddCurrentDirectoryImport(literal.Value, arguments.Prefix);
            }
            return GetNamedImport(arguments) is { } named && TryAddNamed(named, arguments.Prefix);
        }

        bool TryAddJoinedImport(WorkspaceModuleFolderLoad.JoinedPath joined, string? prefix) =>
            VerifyJoin(joined) && TryAddImport(joined.Relative, prefix, joined: true);

        bool VerifyJoin(WorkspaceModuleFolderLoad.JoinedPath joined)
        {
            // In a nested caller the enclosing script can introduce a shadow before entry.
            if (localNames.Contains(joined.Command) || Names.Equals(joined.Command, WorkspaceModuleFolderLoad.JoinPath) &&
                !ReferenceEquals(body.Scope, script) && script.Find(node => node is FunctionDefinitionAst function &&
                    Names.Equals(CommandSignatureContext.UnqualifiedName(function), WorkspaceModuleFolderLoad.JoinPath), true) is not null)
                return false;
            importers.Add(joined.Command);
            hasJoinedImport = true;
            return true;
        }

        bool TryAddImport(string relative, string? prefix, bool joined = false)
        {
            if (usingImports.Count + imports.Count + namedImports.Count == MaxImports ||
                WorkspaceModuleExports.ResolvePath(workspace, directory, relative) is not { } path ||
                joined && path.IndexOfAny(['[', ']', '*', '?', '`']) >= 0)
                return false;
            imports.Add((path, prefix));
            return true;
        }

        bool TryAddNamed(WorkspaceModuleExports.Requirement named, string? prefix)
        {
            if (usingImports.Count + imports.Count + namedImports.Count == MaxImports || context?.ModulePath is null) return false;
            namedImports.Add((named, prefix));
            return true;
        }

        bool TryAddCurrentDirectoryImport(string relative, string? prefix)
        {
            if (usingImports.Count + imports.Count + namedImports.Count == MaxImports ||
                WorkspaceRelativePath.Resolve(workspace, context?.Directory, relative, token) is not { } path) return false;
            imports.Add((path, prefix));
            hasRelativeImport = true;
            return true;
        }
    }

    private static bool IsLiteralCallerArgument(CommandElementAst argument) => argument is ConstantExpressionAst or
        CommandParameterAst { Argument: null or ConstantExpressionAst };

    internal static bool MightImportWorkspaceModule(string source) =>
        source.Contains("PSScriptRoot", StringComparison.OrdinalIgnoreCase) || source.Contains(ImportCommand, StringComparison.OrdinalIgnoreCase) ||
        source.Contains("#requires", StringComparison.OrdinalIgnoreCase) && source.Contains("-Modules", StringComparison.OrdinalIgnoreCase) ||
        source.Contains("using", StringComparison.OrdinalIgnoreCase) && source.Contains("module", StringComparison.OrdinalIgnoreCase);

    internal static bool MightImportFromCurrentDirectory(string source) =>
        WorkspaceRelativePath.MightAppear(source) && source.Contains(ImportCommand, StringComparison.OrdinalIgnoreCase);

    private static bool IsModulePath(string path) => path.EndsWith(".psd1", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".psm1", StringComparison.OrdinalIgnoreCase);

    private sealed record ModulePathInitializer(VariablePath Variable, string Relative, bool CurrentDirectoryRelative = false,
        WorkspaceModuleFolderLoad.JoinedPath? Join = null);

    private static ModulePathInitializer? FindModulePathInitializer(CommandAst import, NamedBlockAst block, VariableExpressionAst variable)
    {
        var name = variable.VariablePath.UserPath;
        if (variable.Splatted || !variable.VariablePath.IsUnqualified ||
            !WorkspaceModuleFolderLoad.IsOrdinaryLoaderVariable(name) || block.Parent is not ScriptBlockAst scope ||
            (scope.ParamBlock?.Parameters ?? (scope.Parent as FunctionDefinitionAst)?.Parameters)?.Any(
                parameter => CalculatedPipelineCompletion.SameVariableName(parameter.Name, name)) == true)
            return null;

        // The enclosing scan already rejects unproven calls, branches and member writes.
        // Bind only a single leading assignment in this block, never a value from another scope.
        var assignments = block.Statements.TakeWhile(statement => !ReferenceEquals(statement, import.Parent))
            .OfType<AssignmentStatementAst>().Where(assignment => assignment.Left is VariableExpressionAst target &&
                CalculatedPipelineCompletion.SameVariableName(target, name)).Take(2).ToArray();
        return assignments is [var assignment] ? ReadModulePathInitializer(assignment) : null;
    }

    private static ModulePathInitializer? ReadModulePathInitializer(StatementAst statement)
    {
        if (statement is not AssignmentStatementAst { Operator: TokenKind.Equals,
            Left: VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true } target } assignment ||
            !WorkspaceModuleFolderLoad.IsOrdinaryLoaderVariable(target.VariablePath.UserPath)) return null;

        var expression = (assignment.Right as CommandExpressionAst) is { Redirections.Count: 0 } value ? value.Expression : null;
        var join = assignment.Right is PipelineAst { Background: false, PipelineElements: [CommandAst { Redirections.Count: 0 } command] }
            ? WorkspaceModuleFolderLoad.ReadJoinedPath(command) : WorkspaceModuleFolderLoad.ReadJoinedPath(expression);
        if (join is not null && IsModulePath(join.Relative)) return new(target.VariablePath, join.Relative, Join: join);
        if (expression is not null && GetRelativeImport(expression) is { } relative && IsModulePath(relative))
            return new(target.VariablePath, relative);
        return expression is StringConstantExpressionAst literal && WorkspaceScriptInvocation.IsOrdinaryPathLiteral(literal) &&
            WorkspaceRelativePath.IsExplicit(literal.Value) && IsModulePath(literal.Value)
            ? new(target.VariablePath, literal.Value, CurrentDirectoryRelative: true) : null;
    }

    private sealed record ImportArguments(ExpressionAst Name, bool FullyQualified, string? Prefix);

    private static ImportArguments? ReadImportArguments(CommandAst command)
    {
        ExpressionAst? module = null;
        string? prefix = null;
        var fullyQualified = false;
        var force = false;
        var elements = command.CommandElements;
        for (var index = 1; index < elements.Count; index++)
        {
            if (elements[index] is not CommandParameterAst parameter)
            {
                if (module is not null || elements[index] is not ExpressionAst positional) return null;
                module = positional;
                continue;
            }
            if (Names.Equals(parameter.ParameterName, "Force") && parameter.Argument is null && !force)
            {
                force = true;
                continue;
            }
            var argument = parameter.Argument ?? (++index < elements.Count ? elements[index] as ExpressionAst : null);
            if (argument is null) return null;
            if (module is null && (Names.Equals(parameter.ParameterName, "Name") || Names.Equals(parameter.ParameterName, "FullyQualifiedName")))
            {
                module = argument;
                fullyQualified = Names.Equals(parameter.ParameterName, "FullyQualifiedName");
            }
            else if (prefix is null && Names.Equals(parameter.ParameterName, "Prefix") &&
                     argument is StringConstantExpressionAst literal && WorkspaceModuleExports.IsLiteralPrefix(literal.Value))
                prefix = literal.Value;
            else return null;
        }
        return module is null ? null : new(module, fullyQualified, prefix);
    }

    private static WorkspaceModuleExports.Requirement? GetNamedImport(ImportArguments arguments)
    {
        if (arguments.FullyQualified)
            return arguments.Name is HashtableAst table && WorkspaceModuleExports.ReadRequirements(table) is [{ IsName: true } spec]
                ? spec : null;
        return arguments.Name is StringConstantExpressionAst literal && WorkspaceNamedModuleLookup.IsName(literal.Value)
            ? new(literal.Value, null, null, null, null) : null;
    }

    private static string? GetRelativeImport(ExpressionAst argument)
    {
        if (argument is not ExpandableStringExpressionAst
            {
                StringConstantType: StringConstantType.DoubleQuoted,
                NestedExpressions: [VariableExpressionAst { VariablePath.IsUnqualified: true } root]
            } literal || !Names.Equals(root.VariablePath.UserPath, "PSScriptRoot"))
            return null;

        var raw = literal.Extent.Text;
        var variable = root.Extent.Text;
        var separator = variable.Length + 1;
        return (Names.Equals(variable, "$PSScriptRoot") || Names.Equals(variable, "${PSScriptRoot}")) &&
            root.Extent.StartOffset == literal.Extent.StartOffset + 1 && raw.Length > separator + 2 &&
            raw[0] == '"' && raw[^1] == '"' && raw[separator] is '/' or '\\' ? raw[(separator + 1)..^1] : null;
    }

    private static EditorDraftCompletion.CompletionSlot? FindQualifiedSlot(string source, int caret, ScriptBlockAst script)
    {
        var command = script.Find(node => node is CommandAst candidate &&
            candidate.CommandElements[0] is StringConstantExpressionAst literal &&
            literal.Extent.StartOffset < caret && caret <= literal.Extent.EndOffset &&
            literal.Value == literal.Extent.Text && literal.Value.Contains('\\') && IsCommandSpelling(literal.Value), true) as CommandAst;
        if (command is null) return null;
        var span = command.CommandElements[0].Extent;
        return new(command, span, source[span.StartOffset..caret], EditorDraftCompletion.SlotKind.CommandName);
    }

    private static CommandAst? FindValueCommand(string source, int caret, ScriptBlockAst script) =>
        script.Find(node => node is CommandAst command && command.Extent.StartOffset < caret &&
            (caret <= command.Extent.EndOffset || IsHorizontalSpace(source.AsSpan(command.Extent.EndOffset,
                caret - command.Extent.EndOffset))), true) as CommandAst;

    private static bool IsCommandSpelling(string name) => CommandSignatureContext.IsCommandName(name) ||
        name.EndsWith('\\') && CommandSignatureContext.IsCommandName(name + "X");

    private static bool IsUnsafeCallerParameter(ParameterAst parameter) =>
        parameter.DefaultValue is not null || Names.Equals(parameter.Name.VariablePath.UserPath, "PSScriptRoot");

    private static bool IsHorizontalSpace(ReadOnlySpan<char> text) => text.IndexOfAnyExcept(' ', '\t') < 0;

    private static bool IsSupportedPipelineInput(CommandBaseAst element) => element switch
    {
        CommandAst { InvocationOperator: TokenKind.Unknown } command => !EditorDraftScope.ChangesCommandBindings(command),
        CommandExpressionAst { Redirections.Count: 0, Expression: VariableExpressionAst or ConstantExpressionAst } => true,
        _ => false
    };
}
