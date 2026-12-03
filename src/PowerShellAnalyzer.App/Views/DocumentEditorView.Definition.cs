using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    private CancellationTokenSource? _definitionRequest;

    internal Task GoToDefinitionAtCaretAsync() => GoToDefinitionAsync(Editor.CaretOffset);

    private bool TryHandleDefinitionKey(KeyEventArgs e)
    {
        if (e.Key == Key.F12 && e.KeyModifiers == KeyModifiers.Alt)
        {
            e.Handled = true;
            _ = GoToDefinitionAtCaretAsync();
            return true;
        }
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && _definitionRequest is { } request)
        {
            request.Cancel();
            return true;
        }
        return false;
    }

    private static bool CanResolveWorkspaceDefinition(MainWindowViewModel owner, DocumentTabViewModel document) =>
        Path.IsPathFullyQualified(owner.WorkspaceFolderPath) && document.SourcePath is { } sourcePath &&
        Path.IsPathFullyQualified(sourcePath) &&
        (sourcePath.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) || sourcePath.EndsWith(".psm1", StringComparison.OrdinalIgnoreCase)) &&
        (PowerShellScriptParseService.MightImportWorkspaceModule(document.Text) ||
            PowerShellScriptParseService.MightInvokeWorkspaceScript(document.Text));

    private async Task GoToDefinitionAsync(int offset)
    {
        _definitionRequest?.Cancel();
        _delimiterRequest?.Cancel();
        if (DataContext is not DocumentTabViewModel caller || Editor.Document is not { } editorDocument ||
            this.FindAncestorOfType<DocumentAreaView>() is not { } area ||
            this.FindAncestorOfType<MainWindow>() is not { DataContext: MainWindowViewModel owner } window ||
            owner.SelectedRunspace is not { } runspace ||
            !ReferenceEquals(owner.SelectedDocument, caller) || !FocusEditor())
        {
            return;
        }

        DismissCompletion();
        DismissSignatureHelp();
        DismissDataTip();
        CancelAliasExpansion();
        var workspace = owner.WorkspaceFolderPath;
        var workspaceRevision = owner.DefinitionWorkspaceRevision;
        var text = editorDocument.Text;
        var callerPath = caller.SourcePath;
        var callerRevision = caller.TextRevision;
        var commandLookupAllowed = !runspace.IsBusy && !runspace.IsDebuggerStopped;
        var hasWorkspaceImports = commandLookupAllowed && CanResolveWorkspaceDefinition(owner, caller);
        var snapshots = hasWorkspaceImports ? owner.Documents.Where(document => !ReferenceEquals(document, caller) && document.SourcePath is not null)
            .Select(document => (Document: document, Snapshot: new WorkspaceScriptSnapshot(document.SourcePath!, document.Text, document.TextRevision)))
            .ToArray() : [];
        var workspaceRequest = hasWorkspaceImports ? new DotSourcedDefinitionRequest(workspace,
            new WorkspaceScriptSnapshot(callerPath!, text, callerRevision), offset, snapshots.Select(item => item.Snapshot).ToArray()) : null;
        SourceParameterUse? parameter = null;

        using var request = new CancellationTokenSource();
        _definitionRequest = request;
        window.DataContextChanged += Cancel;
        window.Deactivated += Cancel;
        DetachedFromVisualTree += Cancel;
        DataContextChanged += Cancel;
        Editor.DocumentChanged += Cancel;
        Editor.TextArea.LostFocus += Cancel;
        Editor.TextArea.Caret.PositionChanged += Cancel;
        owner.PropertyChanged += OwnerChanged;
        owner.Documents.CollectionChanged += DocumentsChanged;
        runspace.PropertyChanged += RunspaceChanged;
        caller.PropertyChanged += SnapshotChanged;
        foreach (var candidate in snapshots)
        {
            candidate.Document.PropertyChanged += SnapshotChanged;
        }

        try
        {
            var variable = await PowerShellScriptParseService.GetSourceVariableNavigationAsync(
                new WorkspaceSource(callerPath, caller.Title, text, null), offset, request.Token);
            if (!CanApplyReply()) return;
            if (variable.IsVariable)
            {
                if (variable.Definition is { } definitionSite)
                    ApplyDefinition(caller, variable.References!.Name, definitionSite.Offset);
                else
                    owner.StatusText = "No source-local variable definition found. Caller, provider and callback scopes are not inferred.";
                return;
            }
            if (!commandLookupAllowed)
            {
                owner.StatusText = "Command definition lookup needs an idle runspace. Source-local variable lookup is available during debugging.";
                return;
            }

            var typeRequest = workspaceRequest is null ? null : new WorkspaceCompletionRequest(workspaceRequest.WorkspaceRoot,
                workspaceRequest.Caller, workspaceRequest.CaretOffset, workspaceRequest.OpenScripts);
            var type = await runspace.Session.GetSourceTypeDefinitionAsync(text, offset, typeRequest, request.Token);
            if (!CanApplyReply()) return;
            if (type.IsTypeReference)
            {
                if (type.Location is not { } location)
                {
                    owner.StatusText = "No verified PowerShell type or member definition. Dynamic receivers and ambiguous overloads are not guessed.";
                    return;
                }
                if (location.Witness is { } proof && !await VerifySourcesAsync(proof)) return;
                if (location.Target is not { } typeSource)
                {
                    ApplyDefinition(caller, location.Name, location.Offset);
                    return;
                }
                var typeTarget = location.FromOpenDraft
                    ? Array.Find(snapshots, candidate => ReferenceEquals(candidate.Snapshot, typeSource)).Document
                    : location.Witness is { } typeWitness
                        ? owner.OpenVerifiedWorkspaceScript(new(typeSource, location.Offset, false, typeWitness)) : null;
                if (typeTarget is not null && (!location.FromOpenDraft ||
                    owner.Documents.Contains(typeTarget) && Matches(typeTarget, typeSource)))
                    ApplyDefinition(typeTarget, location.Name, location.Offset, module: location.Module);
                else
                    owner.StatusText = "The open document differs from the type definition. Try Go to Definition again.";
                return;
            }

            parameter = await PowerShellScriptParseService.GetSourceParameterUseAsync(text, offset, request.Token);
            if (!CanApplyReply()) return;
            var commandOffset = parameter?.CommandOffset ?? offset;
            if (workspaceRequest is not null) workspaceRequest = workspaceRequest with { CaretOffset = commandOffset };

            if (workspaceRequest is not null && PowerShellScriptParseService.MightNavigateToWorkspaceScript(text, commandOffset))
            {
                var script = await runspace.Session.GetWorkspaceScriptDefinitionAsync(
                    new(workspaceRequest.WorkspaceRoot, workspaceRequest.Caller, commandOffset, workspaceRequest.OpenScripts), request.Token);
                if (!CanApplyReply()) return;
                if (script is not null)
                {
                    var destination = await ResolveDestinationAsync(script.Target.Text, script.Target.SourcePath, script.Offset, scriptEntry: true);
                    if (destination is null) return;
                    if (!await VerifySourcesAsync(script.DiskWitness)) return;
                    var targetScript = script.FromOpenDraft
                        ? Array.Find(snapshots, candidate => ReferenceEquals(candidate.Snapshot, script.Target)).Document
                        : owner.OpenVerifiedWorkspaceScript(script);
                    if (targetScript is not null && (!script.FromOpenDraft || owner.Documents.Contains(targetScript) && Matches(targetScript, script.Target)))
                        ApplyDefinition(targetScript, parameter is null ? targetScript.Title : destination.Name, destination.Offset);
                    return;
                }
            }

            var local = await runspace.Session.GetBufferDefinitionAsync(text, commandOffset, workspaceRequest, request.Token);
            if (!CanApplyReply())
            {
                return;
            }
            if (local is not null)
            {
                var destination = await ResolveDestinationAsync(text, local.Name, local.NameOffset);
                if (destination is not null && (local.ImportWitness is null || await VerifySourcesAsync(local.ImportWitness)))
                    ApplyDefinition(caller, destination.Name, destination.Offset);
                return;
            }

            var definition = workspaceRequest is null ? null :
                await runspace.Session.GetDotSourcedDefinitionAsync(workspaceRequest, request.Token);
            if (!CanApplyReply())
            {
                return;
            }

            if (definition is not { } result)
            {
                var module = workspaceRequest is null ? null : await runspace.Session.GetWorkspaceModuleDefinitionAsync(
                    new(workspaceRequest.WorkspaceRoot, workspaceRequest.Caller, commandOffset, workspaceRequest.OpenScripts), request.Token);
                if (!CanApplyReply()) return;
                if (module is not null)
                {
                    var destination = await ResolveDestinationAsync(module.Target.Text, module.Name, module.NameOffset);
                    if (destination is null || !await VerifySourcesAsync(module.DiskWitness))
                        return;
                    var moduleTarget = module.FromOpenDraft
                        ? Array.Find(snapshots, candidate => ReferenceEquals(candidate.Snapshot, module.Target)).Document
                        : owner.OpenVerifiedModuleDefinition(module);
                    if (moduleTarget is not null && (!module.FromOpenDraft || owner.Documents.Contains(moduleTarget) && Matches(moduleTarget, module.Target)))
                        ApplyDefinition(moduleTarget, destination.Name, destination.Offset, module.IsLoaded, module.ModuleName);
                    else
                        owner.StatusText = "The open document differs from the module definition. No edits were changed.";
                    return;
                }

                var loaded = await runspace.Session.GetLoadedDefinitionAsync(text, commandOffset, request.Token);
                if (!CanApplyReply())
                {
                    return;
                }
                if (loaded is null)
                {
                    owner.StatusText = parameter is null
                        ? "No verified definition found in this draft, its helpers or local modules, or the selected runspace."
                        : $"No verified source declaration found for -{parameter.Spelling}. Built-in or dynamic parameters may not have a source declaration.";
                }
                else if (await ResolveDestinationAsync(loaded.Target.Text, loaded.Name, loaded.NameOffset) is { } destination &&
                         await VerifySourcesAsync(loaded.DiskWitness))
                {
                    if (owner.OpenVerifiedLoadedDefinition(loaded) is { } loadedTarget)
                    {
                        ApplyDefinition(loadedTarget, destination.Name, destination.Offset, loaded: true);
                    }
                    else
                    {
                        owner.StatusText = "The open document differs from the loaded definition. No edits were changed.";
                    }
                }
                return;
            }

            var helperDestination = await ResolveDestinationAsync(result.Target.Text, result.Name, result.NameOffset);
            if (helperDestination is null)
            {
                return;
            }

            DocumentTabViewModel? target;
            if (result.DiskWitness is { } witness)
            {
                if (!await VerifySourcesAsync(witness))
                {
                    return;
                }
                target = owner.AddVerifiedDefinitionDocument(result);
                if (target is null)
                {
                    return;
                }
            }
            else
            {
                target = Array.Find(snapshots, candidate => ReferenceEquals(candidate.Snapshot, result.Target)).Document;
                if (target is null || !owner.Documents.Contains(target) || !Matches(target, result.Target))
                {
                    return;
                }
            }

            ApplyDefinition(target, helperDestination.Name, helperDestination.Offset);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (InvalidOperationException) when (request.IsCancellationRequested)
        {
            // The runspace can close while the request is being canceled.
        }
        finally
        {
            window.DataContextChanged -= Cancel;
            window.Deactivated -= Cancel;
            DetachedFromVisualTree -= Cancel;
            DataContextChanged -= Cancel;
            Editor.DocumentChanged -= Cancel;
            Editor.TextArea.LostFocus -= Cancel;
            Editor.TextArea.Caret.PositionChanged -= Cancel;
            owner.PropertyChanged -= OwnerChanged;
            owner.Documents.CollectionChanged -= DocumentsChanged;
            runspace.PropertyChanged -= RunspaceChanged;
            caller.PropertyChanged -= SnapshotChanged;
            foreach (var candidate in snapshots)
            {
                candidate.Document.PropertyChanged -= SnapshotChanged;
            }
            if (ReferenceEquals(_definitionRequest, request))
            {
                _definitionRequest = null;
            }
        }

        async Task<SourceParameterDeclaration?> ResolveDestinationAsync(string source, string command, int position, bool scriptEntry = false)
        {
            if ((uint)position >= (uint)source.Length) return null;
            if (parameter is not { } use) return new(command, position);
            var location = await PowerShellScriptParseService.GetSourceParameterDeclarationAsync(
                source, use, position, scriptEntry, request.Token);
            if (!CanApplyReply()) return null;
            if (location is null)
                owner.StatusText = $"No source declaration for -{use.Spelling} in this command. Use the full parameter name or a declared alias.";
            return location;
        }

        async Task<bool> VerifySourcesAsync(IDefinitionDiskWitness witness)
        {
            var isCurrent = await witness.IsCurrentAsync(request.Token);
            if (!CanApplyReply())
            {
                return false;
            }
            if (!isCurrent)
            {
                owner.StatusText = "The definition source changed. Try Go to Definition again.";
            }
            return isCurrent;
        }

        void ApplyDefinition(DocumentTabViewModel target, string name, int nameOffset, bool loaded = false, string? module = null)
        {
            if ((uint)nameOffset >= (uint)target.Text.Length)
            {
                return;
            }

            owner.RecordSourceJump(new(caller, offset), target, nameOffset);
            var targetRevision = target.TextRevision;
            var targetPath = target.SourcePath;
            target.CaretOffset = nameOffset;
            owner.SelectedDocument = target;
            var kind = parameter is null ? "definition" : "parameter definition";
            var origin = loaded ? $"Loaded {kind}" : module is not null ? $"Module {kind} ({module})" :
                parameter is null ? "Definition" : "Parameter definition";
            owner.StatusText = $"{origin}: {name} in {target.Title}";
            area.RevealSourceLocation(target, nameOffset, () =>
                IsCurrentWorkspace() && ReferenceEquals(owner.SelectedDocument, target) && owner.Documents.Contains(target) &&
                target.TextRevision == targetRevision && target.SourcePath == targetPath && target.CaretOffset == nameOffset);
        }

        bool CanApplyReply() => !request.IsCancellationRequested && ReferenceEquals(_definitionRequest, request) &&
            IsCurrentWorkspace() && ReferenceEquals(owner.SelectedDocument, caller) &&
            ReferenceEquals(DataContext, caller) && ReferenceEquals(Editor.Document, editorDocument) &&
            Editor.TextArea.IsFocused && caller.TextRevision == callerRevision && caller.SourcePath == callerPath;
        bool IsCurrentWorkspace() => ReferenceEquals(window.DataContext, owner) &&
            ReferenceEquals(owner.SelectedRunspace, runspace) &&
            (!commandLookupAllowed || !runspace.IsBusy && !runspace.IsDebuggerStopped) &&
            workspaceRevision == owner.DefinitionWorkspaceRevision && workspace == owner.WorkspaceFolderPath;
        static bool Matches(DocumentTabViewModel document, WorkspaceScriptSnapshot snapshot) =>
            document.TextRevision == snapshot.Revision && document.SourcePath == snapshot.SourcePath;

        void Cancel(object? sender, EventArgs args) => request.Cancel();
        void DocumentsChanged(object? sender, NotifyCollectionChangedEventArgs args) => request.Cancel();

        void OwnerChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName is nameof(MainWindowViewModel.SelectedDocument) or
                nameof(MainWindowViewModel.SelectedRunspace) or nameof(MainWindowViewModel.WorkspaceFolderPath))
            {
                request.Cancel();
            }
        }

        void RunspaceChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName is nameof(RunspaceTabViewModel.IsBusy) or nameof(RunspaceTabViewModel.IsDebuggerStopped))
            {
                request.Cancel();
            }
        }

        void SnapshotChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName is nameof(DocumentTabViewModel.Text) or nameof(DocumentTabViewModel.SourcePath))
            {
                request.Cancel();
            }
        }
    }

    internal void FocusSourceLocation(int offset)
    {
        Editor.Select(offset, 0);
        RevealOffset(offset);
        FocusEditor();
    }
}
