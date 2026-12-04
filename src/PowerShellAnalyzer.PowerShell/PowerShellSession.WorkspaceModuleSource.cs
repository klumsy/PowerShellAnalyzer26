using System.Collections;
using System.Management.Automation;
using System.Management.Automation.Language;
using System.Management.Automation.Runspaces;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public Task<WorkspaceModuleDefinitionLocation?> GetWorkspaceModuleDefinitionAsync(
        WorkspaceCompletionRequest request, CancellationToken cancellationToken = default) =>
        Task.Run(() => FindWorkspaceModuleDefinitionAsync(request, cancellationToken), cancellationToken);

    private SourceOutputCompletion.Declaration? ReadWorkspaceOutputDeclaration(WorkspaceCompletionRequest request, IReadOnlyList<VariablePath> receivers,
        Func<string, bool> hasLiveCommand, Func<WorkspaceModuleCompletion.ModuleBindings, bool> confirm, CancellationToken token)
    {
        var source = request.Caller.Text;
        var preamble = WorkspaceModuleCompletion.MaskWorkspacePreamble(source);
        if (preamble is null && WorkspaceScriptInvocation.MightCallScript(source) &&
            WorkspaceScriptInvocation.ReadOutput(request,
                path => HasWorkspaceScriptOverride(_runspace.SessionStateProxy.InvokeCommand, path), token,
                WorkspaceRelativePath.MightAppear(source) ? ReadWorkspaceScriptDirectory() : null) is { } script)
            return script.Declaration with
            {
                Witness = new OutputTypeWitness(script.Declaration.Witness, async cancellation =>
                    await ConfirmDefinitionAsync(commands => CanUseWorkspaceScript(commands, script.InvocationPath, script.Directory) &&
                        HasNoModuleInvocationDefaults() && ReceiversUnbound() ? script.InvocationPath : null,
                        cancellation).ConfigureAwait(false) is not null)
            };
        if (PowerShellScriptParseService.MightImportWorkspaceModule(source) &&
            WorkspaceModuleCompletion.Resolve(request, preamble?.Text ?? source, preamble, context: null, token,
                ReadWorkspaceRequirementContext(preamble, source), resultProducer: true) is { } module)
            return !hasLiveCommand(module.InvocationName) && confirm(module.NativeBindings)
                ? Project(module.Export.Function, module.Export.RelativePath, module.PossibleShadows!, module.Witness,
                    module.InvocationName, module.NativeBindings)
                : null;
        if (preamble is null && DotSourcedDefinitionResolver.FindCallSite(request.WorkspaceRoot, request.Caller, request.CaretOffset,
                token, resultProducer: true) is { } site && !site.LocalNames.Contains(site.Name.Value) && !hasLiveCommand(site.Name.Value) &&
            DotSourcedDefinitionResolver.ReadGraph(site, request.OpenScripts, token) is { } graph &&
            graph.Find(site.Name.Value) is { } declaration && graph.IsCurrent(token) &&
            ConfirmDotSourcedLoaders(_runspace.SessionStateProxy.InvokeCommand, graph, token))
            return Project(declaration.Definition, declaration.Source.RelativePath,
                graph.Declarations.Select(command => command.Definition.Name).ToHashSet(StringComparer.OrdinalIgnoreCase),
                WitnessDotSourcedLoaders(graph, site.Name.Value), site.Name.Value);
        return null;

        bool ReceiversUnbound() => !receivers.Any(HasLiveDraftVariable);

        SourceOutputCompletion.Declaration? Project(FunctionDefinitionAst function, string path, IReadOnlySet<string> shadows,
            IDefinitionDiskWitness witness, string invocation, WorkspaceModuleCompletion.ModuleBindings? bindings = null) =>
            SourceOutputCompletion.ReadShape(function.Body, null, allowDeclaredType: true, token) is { } shape
            ? new(shape, path, shadows, new OutputTypeWitness(witness, async cancellation =>
                await ConfirmDefinitionAsync(commands => HasNoModuleInvocationDefaults() &&
                        !HasEditorCompletionCommand(commands, invocation) && ReceiversUnbound() &&
                        (bindings is null || ConfirmNativeWorkspaceModuleCommands(commands, bindings, cancellation))
                        ? invocation : null, cancellation).ConfigureAwait(false) is not null)) : null;
    }

    private sealed record OutputTypeWitness(IDefinitionDiskWitness? Source, Func<CancellationToken, Task<bool>> Binding)
        : IDefinitionDiskWitness
    {
        public async Task<bool> IsCurrentAsync(CancellationToken cancellationToken) =>
            (Source is null || await Source.IsCurrentAsync(cancellationToken).ConfigureAwait(false)) &&
            await Task.Run(() => Binding(cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private IDefinitionDiskWitness WitnessOutputConsumer(IDefinitionDiskWitness source, string name, Type expected) =>
        new OutputTypeWitness(source, async token =>
            await ConfirmDefinitionAsync(commands =>
                HasNoModuleInvocationDefaults() &&
                ResolveLoadedCommand(commands, name, token, out _, preferLive: true) is CmdletInfo { ImplementingType: var actual } &&
                actual == expected ? name : null, token).ConfigureAwait(false) is not null);

    private IDefinitionDiskWitness? TryWitnessStoredNotes(IDefinitionDiskWitness source, IReadOnlyList<string> names) =>
        HasPlainRecordTypeData(names) ? new OutputTypeWitness(source, async token =>
            await ConfirmDefinitionAsync(_ => HasPlainRecordTypeData(names) ? names : null, token).ConfigureAwait(false) is not null) : null;

    private IDefinitionDiskWitness? TryWitnessShouldProcess(IDefinitionDiskWitness source, ConfirmImpact impact) =>
        DoesNotPrompt(impact) ? new OutputTypeWitness(source, async token =>
            await ConfirmDefinitionAsync(_ => DoesNotPrompt(impact) ? source : null, token).ConfigureAwait(false) is not null) : null;

    private IDefinitionDiskWitness? TryWitnessCollectionMethod(IDefinitionDiskWitness source, Type type, string name)
    {
        return IsUnshadowed() ? new OutputTypeWitness(source, async token =>
            await ConfirmDefinitionAsync(_ => IsUnshadowed() ? name : null, token).ConfigureAwait(false) is not null) : null;

        bool IsUnshadowed()
        {
            var previous = Runspace.DefaultRunspace;
            try
            {
                Runspace.DefaultRunspace = _runspace;
                return PowerShellCollectionSignatures.IsUnshadowedIntrinsic(type, name);
            }
            finally { Runspace.DefaultRunspace = previous; }
        }
    }

    private bool DoesNotPrompt(ConfirmImpact impact)
    {
        var variables = _runspace.SessionStateProxy.PSVariable;
        return variables.GetValue("WhatIfPreference") is false &&
            variables.GetValue("ConfirmPreference") is ConfirmImpact preference && Enum.IsDefined(preference) &&
            (preference == ConfirmImpact.None || preference > impact);
    }

    private bool HasPlainRecordTypeData(IReadOnlyList<string> names)
    {
        if (!HasNoModuleInvocationDefaults()) return false;
        // Check ETS metadata without constructing or reading a script object. A live update can
        // introduce a property that the draft cannot replace, even with -Force.
        using var query = System.Management.Automation.PowerShell.Create();
        query.Runspace = _runspace;
        query.AddCommand(new CmdletInfo("Get-TypeData", typeof(Microsoft.PowerShell.Commands.GetTypeDataCommand)))
            .AddParameter("TypeName", new[] { "System.Management.Automation.PSCustomObject", "System.Object" });
        try
        {
            var types = RunWithoutBreakpoints(() => query.Invoke<TypeData>());
            return !query.HadErrors && types.All(type => type.TypeAdapter is null &&
                !type.Members.Keys.Intersect(names, StringComparer.OrdinalIgnoreCase).Any() &&
                !type.Members.Values.Any(member => member is ScriptPropertyData or CodePropertyData or AliasPropertyData));
        }
        catch (RuntimeException)
        {
            return false;
        }
    }

    private IDefinitionDiskWitness? TryWitnessXmlMembers(IDefinitionDiskWitness source, IReadOnlyList<string> names) =>
        HasPlainXmlTypeData(names) ? new OutputTypeWitness(source, async token =>
            await ConfirmDefinitionAsync(_ => HasPlainXmlTypeData(names) ? names : null, token).ConfigureAwait(false) is not null) : null;

    private bool HasPlainXmlTypeData(IReadOnlyList<string> names)
    {
        using var query = System.Management.Automation.PowerShell.Create();
        query.Runspace = _runspace;
        query.AddCommand(new CmdletInfo("Get-TypeData", typeof(Microsoft.PowerShell.Commands.GetTypeDataCommand)))
            .AddParameter("TypeName", new[] { "System.Xml.XmlDocument", "System.Xml.XmlElement", "System.Xml.XmlElement#*",
                "System.Xml.XmlNode", "System.Object", WildcardPattern.Escape("System.Object[]"), "System.Array", "System.String" });
        try
        {
            var types = RunWithoutBreakpoints(() => query.Invoke<TypeData>());
            return !query.HadErrors && types.All(type => type.TypeAdapter is null && type.TypeConverter is null &&
                !type.Members.Keys.Intersect(names, StringComparer.OrdinalIgnoreCase).Any());
        }
        catch (RuntimeException)
        {
            return false;
        }
    }

    private SplatKeyCompletion.WorkspaceParameters? ReadWorkspaceSplatParameters(WorkspaceCompletionRequest proof,
        int initializerOffset, Func<string, bool> hasLiveCommand, Func<WorkspaceModuleCompletion.ModuleBindings, bool> confirm,
        CancellationToken token)
    {
        var source = proof.Caller.Text;
        var preamble = WorkspaceModuleCompletion.MaskWorkspacePreamble(source);
        if (preamble is null && WorkspaceScriptInvocation.MightCallScript(source) &&
            WorkspaceScriptInvocation.ReadSplatParameters(proof,
                path => HasWorkspaceScriptOverride(_runspace.SessionStateProxy.InvokeCommand, path), token,
                WorkspaceRelativePath.MightAppear(source) ? ReadWorkspaceScriptDirectory() : null) is { } script)
            return script;

        if (PowerShellScriptParseService.MightImportWorkspaceModule(source) &&
            WorkspaceModuleCompletion.Resolve(proof, preamble?.Text ?? source, preamble, context: null, token,
                ReadWorkspaceRequirementContext(preamble, source)) is { } module)
            return !hasLiveCommand(module.InvocationName) && confirm(module.NativeBindings) &&
                DraftFunctionSignature.Read(module.Export.Function, token, allowLiteralValidateSet: module.Export.LiteralValues,
                    allowLiteralHints: module.Export.LiteralValues) is { } signature
                    ? new(signature, module.Export.RelativePath, module.Witness) : null;

        if (preamble is null && DotSourcedDefinitionResolver.FindCallSite(proof.WorkspaceRoot, proof.Caller, proof.CaretOffset,
                token, reviewedInitializerOffset: initializerOffset) is { } site &&
            !site.LocalNames.Contains(site.Name.Value) && !hasLiveCommand(site.Name.Value) &&
            DotSourcedDefinitionResolver.ReadGraph(site, proof.OpenScripts, token) is { } graph &&
            graph.Find(site.Name.Value) is { } declaration && graph.IsCurrent(token) &&
            ConfirmDotSourcedLoaders(_runspace.SessionStateProxy.InvokeCommand, graph, token) &&
            DraftFunctionSignature.Read(declaration.Definition, token, allowLiteralValidateSet: site.CanReadLiteralChoices,
                allowLiteralHints: site.CanReadLiteralChoices) is { } helper)
            return new(helper, declaration.Source.RelativePath, WitnessDotSourcedLoaders(graph, site.Name.Value));
        return null;
    }

    private async Task<WorkspaceModuleDefinitionLocation?> FindWorkspaceModuleDefinitionAsync(
        WorkspaceCompletionRequest request, CancellationToken cancellationToken, bool allowCapturedPipeline = false)
    {
        var preamble = WorkspaceModuleCompletion.MaskWorkspacePreamble(request.Caller.Text);
        var requirements = await CaptureWorkspaceRequirementsAsync(preamble, request.Caller.Text, cancellationToken).ConfigureAwait(false);
        if (WorkspaceModuleCompletion.Resolve(request, preamble?.Text ?? request.Caller.Text, preamble,
                context: null, cancellationToken, requirements, resultProducer: allowCapturedPipeline) is not { } bound)
            return null;

        // Capture loaded metadata inside the gate, but do not read source files there.
        var selection = await ConfirmDefinitionAsync(commands =>
        {
            var command = ResolveLoadedCommand(commands, bound.InvocationName, cancellationToken, out var blocksDraft, preferLive: true);
            if (blocksDraft)
            {
                return command is FunctionInfo function && LoadedCommandDefinition.Capture(function) is { } loaded
                    ? new ModuleDefinitionSelection(null, loaded, function.ModuleName) : null;
            }
            return ConfirmNativeWorkspaceModuleCommands(commands, bound.NativeBindings, cancellationToken)
                ? new ModuleDefinitionSelection(bound, null, bound.Export.Module) : null;
        }, cancellationToken).ConfigureAwait(false);

        if (selection?.Loaded?.Verify(cancellationToken) is { } source)
            return new(source.Target, source.Name, source.NameOffset, selection.Module, false, true, source.DiskWitness);
        if (selection?.Bound is not { } export || !await export.Witness.IsCurrentAsync(cancellationToken).ConfigureAwait(false))
            return null;

        return new(export.Export.Source, export.Export.Function.Name, export.Export.NameOffset,
            export.Export.Module, export.Export.FromDraft, false, export.Witness)
        {
            RenameScope = export.Export.RenameScope,
            ImportKind = (export.Export.IsPrefixed, export.Export.IsAlias) switch
            {
                (true, true) => WorkspaceModuleImportKind.PrefixedAlias,
                (true, false) => WorkspaceModuleImportKind.Prefixed,
                (false, true) => WorkspaceModuleImportKind.Alias,
                _ => WorkspaceModuleImportKind.Direct
            }
        };
    }

    private bool ConfirmNativeWorkspaceModuleCommands(CommandInvocationIntrinsics commands, WorkspaceModuleCompletion.ModuleBindings bindings,
        CancellationToken token)
    {
        if (bindings.RequiredDirectory is { } requiredDirectory && !string.Equals(requiredDirectory, ReadRequirementDirectory(),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return false;
        if (bindings.NamedModulePath is { } path && WorkspaceNamedModuleLookup.ReadModulePath() != path) return false;
        if (bindings.PendingCommand is { } pending && HasEditorCompletionCommand(commands, pending)) return false;
        if (bindings.PathVariables?.Any(HasLiveDraftVariable) == true) return false;
        if (bindings.ExportListVariables?.Any(name =>
            IsAllScope(_watchSessionState.PSVariable.Get(name)) || IsAllScope(_watchSessionState.PSVariable.Get("global:" + name))) == true)
            return false;
        if (bindings.DirectCallers?.Any(name => commands.GetCommands(name, CommandTypes.Alias, nameIsPattern: false)
            .Any(alias => alias.Visibility == SessionStateEntryVisibility.Public)) == true) return false;
        if ((bindings.HasRelativeImport || bindings.DependencyGraph.Count > 0) && !HasNoModuleInvocationDefaults() ||
            bindings.DependencyGraph.Count > 0 && !ConfirmWorkspaceModuleIdentities(bindings, token))
            return false;
        var hasFolderLoader = false;
        var hasPathJoin = false;
        foreach (var name in bindings.Commands)
        {
            var simpleName = WorkspaceModuleFolderLoad.NativeName(name);
            if (WorkspaceModuleFolderLoad.AliasTarget(name) is { } target)
            {
                var module = target == WorkspaceModuleFolderLoad.ForEachItem ? "Core" : "Utility";
                if (commands.GetCommands(name, CommandTypes.Alias, nameIsPattern: false)
                    .FirstOrDefault(candidate => candidate.Visibility == SessionStateEntryVisibility.Public) is not AliasInfo alias ||
                    !(alias.Definition.Equals(target, StringComparison.OrdinalIgnoreCase) ||
                        alias.Definition.Equals($"Microsoft.PowerShell.{module}\\{target}", StringComparison.OrdinalIgnoreCase))) return false;
            }
            var expected = simpleName.ToUpperInvariant() switch
            {
                "IMPORT-MODULE" => typeof(Microsoft.PowerShell.Commands.ImportModuleCommand),
                "EXPORT-MODULEMEMBER" => typeof(Microsoft.PowerShell.Commands.ExportModuleMemberCommand),
                "GET-CHILDITEM" => typeof(Microsoft.PowerShell.Commands.GetChildItemCommand),
                "JOIN-PATH" => typeof(Microsoft.PowerShell.Commands.JoinPathCommand),
                "FOREACH-OBJECT" => typeof(Microsoft.PowerShell.Commands.ForEachObjectCommand),
                "SELECT-OBJECT" => typeof(Microsoft.PowerShell.Commands.SelectObjectCommand),
                "SET-ALIAS" => typeof(Microsoft.PowerShell.Commands.SetAliasCommand),
                "NEW-ALIAS" => typeof(Microsoft.PowerShell.Commands.NewAliasCommand),
                _ => null
            };
            if (ResolveLoadedCommand(commands, name, token, out _, preferLive: true) is not CmdletInfo { ImplementingType: var actual } ||
                actual != expected) return false;
            hasFolderLoader |= expected == typeof(Microsoft.PowerShell.Commands.GetChildItemCommand);
            hasPathJoin |= expected == typeof(Microsoft.PowerShell.Commands.JoinPathCommand);
        }
        // Join-Path is provider-sensitive, and invocation defaults can change a literal loader.
        if (hasPathJoin && ReadRequirementDirectory() is null ||
            (hasFolderLoader || hasPathJoin) && !HasNoModuleInvocationDefaults()) return false;
        if (!hasFolderLoader) return true;

        token.ThrowIfCancellationRequested();
        using var query = System.Management.Automation.PowerShell.Create();
        query.Runspace = _runspace;
        // Read the metadata with the SDK cmdlet, never the member value or a custom type adapter.
        string[] typesToCheck = ["System.IO.FileInfo", "System.IO.FileSystemInfo", "System.MarshalByRefObject", "System.Object"];
        if (bindings.UsesFileBaseNames)
            typesToCheck = [.. typesToCheck, "System.Array", WildcardPattern.Escape("System.Object[]"), "System.String"];
        query.AddCommand(new CmdletInfo("Get-TypeData", typeof(Microsoft.PowerShell.Commands.GetTypeDataCommand)))
            .AddParameter("TypeName", typesToCheck);
        try
        {
            var types = RunWithoutBreakpoints(() => query.Invoke<TypeData>());
            return !query.HadErrors && types.All(type => type.TypeAdapter is null &&
                !type.Members.Keys.Contains("FullName", StringComparer.OrdinalIgnoreCase)) &&
                (!bindings.UsesFileBaseNames || HasNativeFileBaseName(types));
        }
        catch (RuntimeException)
        {
            return false;
        }

        static bool IsAllScope(PSVariable? variable) => variable?.Options.HasFlag(ScopedItemOptions.AllScope) == true;
    }

    private Task<WorkspaceModuleCompletion.RequirementContext?> CaptureWorkspaceRequirementsAsync(WorkspaceModuleCompletion.Preamble? preamble,
        string source, CancellationToken token) => NeedsWorkspaceDirectory(preamble, source) ?
        ConfirmDefinitionAsync<WorkspaceModuleCompletion.RequirementContext>(_ => ReadWorkspaceRequirementContext(preamble, source), token) :
        Task.FromResult<WorkspaceModuleCompletion.RequirementContext?>(ReadWorkspaceRequirementContext(preamble, source));

    private WorkspaceModuleCompletion.RequirementContext ReadWorkspaceRequirementContext(WorkspaceModuleCompletion.Preamble? preamble, string source) =>
        new(NeedsWorkspaceDirectory(preamble, source) ? ReadRequirementDirectory() : null, WorkspaceNamedModuleLookup.ReadModulePath(),
            ConfirmWorkspaceRequirementsAsync);

    private static bool NeedsWorkspaceDirectory(WorkspaceModuleCompletion.Preamble? preamble, string source) =>
        preamble?.Requirements?.Modules.Any(module => module.UsesCurrentDirectory) == true ||
        preamble?.Imports.Any(module => module.UsingUsesCurrentDirectory) == true ||
        WorkspaceModuleCompletion.MightImportFromCurrentDirectory(source);

    private string? ReadRequirementDirectory() =>
        ReadCurrentFileSystemDirectory() is { } path ? DiskSiblingSource.NormalizeLocalPath(path) : null;

    private async Task<bool> ConfirmWorkspaceRequirementsAsync(WorkspaceModuleCompletion.ModuleBindings bindings, CancellationToken token) =>
        await ConfirmDefinitionAsync(commands => ConfirmNativeWorkspaceModuleCommands(commands, bindings, token) ? bindings : null,
            token).ConfigureAwait(false) is not null;

    private bool HasNoModuleInvocationDefaults()
    {
        var defaults = _runspace.SessionStateProxy.PSVariable.GetValue("PSDefaultParameterValues");
        return defaults is null || (defaults.GetType() == typeof(Hashtable) || defaults.GetType() == typeof(DefaultParameterDictionary)) &&
            ((Hashtable)defaults).Count == 0;
    }

    private bool ConfirmWorkspaceModuleIdentities(WorkspaceModuleCompletion.ModuleBindings bindings, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var query = System.Management.Automation.PowerShell.Create();
        query.Runspace = _runspace;
        query.AddCommand(new CmdletInfo("Get-Module", typeof(Microsoft.PowerShell.Commands.GetModuleCommand))).AddParameter("All");
        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        try
        {
            var loaded = RunWithoutBreakpoints(() => query.Invoke<PSModuleInfo>());
            return !query.HadErrors && loaded.All(module =>
            {
                if (bindings.DependencyGraph.FirstOrDefault(node => node.Name.Equals(module.Name, StringComparison.OrdinalIgnoreCase)) is not { } local)
                    return true;
                if (!(string.Equals(local.Path, module.Path, pathComparison) || string.Equals(local.ScriptPath, module.Path, pathComparison)) ||
                    local.Version != module.Version || local.Guid != module.Guid) return false;
                if (bindings.TypeBindings?.FirstOrDefault(types => string.Equals(types.ModulePath, local.Path, pathComparison)) is not { } expected)
                    return true;
                var declarations = module.GetExportedTypeDefinitions();
                return expected.Declarations.All(pair => declarations.TryGetValue(pair.Key, out var actual) &&
                    string.Equals(actual.Extent.File, local.ScriptPath, pathComparison) && actual.Extent.Text == pair.Value);
            });
        }
        catch (RuntimeException) { return false; }
    }

    private static bool HasNativeFileBaseName(IEnumerable<TypeData> types)
    {
        // This is the pinned SDK's FileInfo ETS getter, not a member that we invoke.
        const string nativeGetter = "if ($this.Extension.Length -gt 0){$this.Name.Remove($this.Name.Length - $this.Extension.Length)}else{$this.Name}";
        var nativeMemberFound = false;
        foreach (var type in types)
        {
            if (type.TypeConverter is not null || type.Members.Keys.Any(name =>
                    new[] { "Name", "Extension", "Length", "Remove" }.Contains(name, StringComparer.OrdinalIgnoreCase))) return false;
            var baseName = type.Members.FirstOrDefault(pair => pair.Key.Equals("BaseName", StringComparison.OrdinalIgnoreCase)).Value;
            if (baseName is null) continue;
            if (!type.TypeName.Equals("System.IO.FileInfo", StringComparison.OrdinalIgnoreCase) ||
                baseName is not ScriptPropertyData { SetScriptBlock: null, GetScriptBlock: { File: null or "" } getter } ||
                getter.Ast.Extent.Text != nativeGetter) return false;
            nativeMemberFound = true;
        }
        return nativeMemberFound;
    }

    private sealed record ModuleDefinitionSelection(WorkspaceModuleCompletion.BoundExport? Bound,
        LoadedCommandDefinition.Source? Loaded, string? Module);

    private static ModuleSignatureSelection? ReadWorkspaceModuleSignature(WorkspaceSignatureHelpRequest request,
        string source, WorkspaceModuleCompletion.Preamble? preamble, CommandSignatureContext context, CancellationToken token,
        WorkspaceModuleCompletion.RequirementContext? requirements)
    {
        if (WorkspaceModuleCompletion.Resolve(new(request.WorkspaceRoot, request.Caller, request.CaretOffset, request.OpenScripts),
                source, preamble, context, token, requirements) is not { } bound ||
            DraftFunctionSignature.Read(bound.Export.Function, token, allowLiteralValidateSet: bound.Export.LiteralValues,
                allowLiteralHints: bound.Export.LiteralValues) is not { } signature)
            return null;
        var origin = bound.Export.FromDraft ? CommandSignatureSource.LocalModuleDraft : CommandSignatureSource.LocalModuleDisk;
        return StaticCommandSignatures.ProjectDeclaration(bound.Export.Function.Name, signature, context, bound.Export.Module, origin) is { } help
            ? new(help with { SourceFileName = bound.Export.RelativePath, SourceDiskWitness = bound.Witness }, bound.NativeBindings) : null;
    }

    private sealed record ModuleSignatureSelection(CommandSignatureHelp Help, WorkspaceModuleCompletion.ModuleBindings NativeBindings);
}
