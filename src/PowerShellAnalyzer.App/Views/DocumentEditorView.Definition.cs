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

            if (workspaceRequest is not null && PowerShellScriptParseService.MightNavigateToWorkspaceScript(text, offset))
            {
                var script = await runspace.Session.GetWorkspaceScriptDefinitionAsync(
                    new(workspaceRequest.WorkspaceRoot, workspaceRequest.Caller, offset, workspaceRequest.OpenScripts), request.Token);
                if (!CanApplyReply()) return;
                if (script is not null)
                {
                    if (!await VerifySourcesAsync(script.DiskWitness)) return;
                    var targetScript = script.FromOpenDraft
                        ? Array.Find(snapshots, candidate => ReferenceEquals(candidate.Snapshot, script.Target)).Document
                        : owner.OpenVerifiedWorkspaceScript(script);
                    if (targetScript is not null && (!script.FromOpenDraft || owner.Documents.Contains(targetScript) && Matches(targetScript, script.Target)))
                        ApplyDefinition(targetScript, targetScript.Title, script.Offset);
                    return;
                }
            }

            var local = await runspace.Session.GetBufferDefinitionAsync(text, offset, workspaceRequest, request.Token);
            if (!CanApplyReply())
            {
                return;
            }
            if (local is not null)
            {
                if (local.ImportWitness is null || await VerifySourcesAsync(local.ImportWitness))
                {
                    ApplyDefinition(caller, local.Name, local.NameOffset);
                }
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
                    new(workspaceRequest.WorkspaceRoot, workspaceRequest.Caller, offset, workspaceRequest.OpenScripts), request.Token);
                if (!CanApplyReply()) return;
                if (module is not null)
                {
                    if ((uint)module.NameOffset >= (uint)module.Target.Text.Length || !await VerifySourcesAsync(module.DiskWitness))
                        return;
                    var moduleTarget = module.FromOpenDraft
                        ? Array.Find(snapshots, candidate => ReferenceEquals(candidate.Snapshot, module.Target)).Document
                        : owner.OpenVerifiedModuleDefinition(module);
                    if (moduleTarget is not null && (!module.FromOpenDraft || owner.Documents.Contains(moduleTarget) && Matches(moduleTarget, module.Target)))
                        ApplyDefinition(moduleTarget, module.Name, module.NameOffset, module.IsLoaded, module.ModuleName);
                    else
                        owner.StatusText = "The open document differs from the module definition. No edits were changed.";
                    return;
                }

                var loaded = await runspace.Session.GetLoadedDefinitionAsync(text, offset, request.Token);
                if (!CanApplyReply())
                {
                    return;
                }
                if (loaded is null)
                {
                    owner.StatusText = "No verified definition found in this draft, its helpers or local modules, or the selected runspace.";
                }
                else if ((uint)loaded.NameOffset < (uint)loaded.Target.Text.Length &&
                    await VerifySourcesAsync(loaded.DiskWitness))
                {
                    if (owner.OpenVerifiedLoadedDefinition(loaded) is { } loadedTarget)
                    {
                        ApplyDefinition(loadedTarget, loaded.Name, loaded.NameOffset, loaded: true);
                    }
                    else
                    {
                        owner.StatusText = "The open document differs from the loaded definition. No edits were changed.";
                    }
                }
                return;
            }

            if ((uint)result.NameOffset >= (uint)result.Target.Text.Length)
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

            ApplyDefinition(target, result.Name, result.NameOffset);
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
            var origin = loaded ? "Loaded definition" : module is null ? "Definition" : $"Module definition ({module})";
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
