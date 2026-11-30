using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    private CancellationTokenSource? _dotSourcedDefinitionRequest;

    private bool TryHandleDotSourcedDefinitionKey(KeyEventArgs e)
    {
        if (e.Key == Key.F12 && e.KeyModifiers == KeyModifiers.Alt)
        {
            e.Handled = true;
            _ = GoToDotSourcedDefinitionAsync(Editor.CaretOffset);
            return true;
        }
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && _dotSourcedDefinitionRequest is { } request)
        {
            request.Cancel();
            return true;
        }
        return false;
    }

    private static bool CanRequestDotSourcedDefinition(MainWindowViewModel owner, DocumentTabViewModel document) =>
        Path.IsPathFullyQualified(owner.WorkspaceFolderPath) && document.SourcePath is { } sourcePath &&
        Path.IsPathFullyQualified(sourcePath) && sourcePath.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) &&
        document.Text.Contains("PSScriptRoot", StringComparison.OrdinalIgnoreCase);

    private async Task GoToDotSourcedDefinitionAsync(int offset)
    {
        _dotSourcedDefinitionRequest?.Cancel();
        if (DataContext is not DocumentTabViewModel caller || Editor.Document is not { } editorDocument ||
            this.FindAncestorOfType<DocumentAreaView>() is not { } area ||
            this.FindAncestorOfType<MainWindow>() is not { DataContext: MainWindowViewModel owner } window ||
            owner.SelectedRunspace is not { IsBusy: false, IsDebuggerStopped: false } runspace ||
            !ReferenceEquals(owner.SelectedDocument, caller) || !CanRequestDotSourcedDefinition(owner, caller) ||
            !FocusEditor())
        {
            return;
        }

        DismissCompletion();
        DismissSignatureHelp();
        DismissDataTip();
        CancelAliasExpansion();
        var workspace = owner.WorkspaceFolderPath;
        var workspaceRevision = owner.DefinitionWorkspaceRevision;
        var callerSnapshot = new WorkspaceScriptSnapshot(caller.SourcePath!, editorDocument.Text, caller.TextRevision);
        var snapshots = owner.Documents.Where(document => !ReferenceEquals(document, caller) && document.SourcePath is not null)
            .Select(document => (Document: document, Snapshot: new WorkspaceScriptSnapshot(document.SourcePath!, document.Text, document.TextRevision)))
            .ToArray();

        using var request = new CancellationTokenSource();
        _dotSourcedDefinitionRequest = request;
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
            var definition = await runspace.Session.GetDotSourcedDefinitionAsync(
                new(workspace, callerSnapshot, offset, snapshots.Select(item => item.Snapshot).ToArray()), request.Token);

            if (!CanApplyReply())
            {
                return;
            }

            if (definition is not { } result)
            {
                owner.StatusText = "No verified dot-sourced definition found in this workspace.";
                return;
            }

            if ((uint)result.NameOffset >= (uint)result.Target.Text.Length)
            {
                return;
            }

            DocumentTabViewModel? target;
            if (result.DiskWitness is { } witness)
            {
                var isCurrent = await witness.IsCurrentAsync(request.Token);
                if (!CanApplyReply())
                {
                    return;
                }
                if (!isCurrent)
                {
                    owner.StatusText = "The definition source changed. Try Go to Definition again.";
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

            owner.RecordSourceJump(new(caller, offset), target, result.NameOffset);
            var targetRevision = target.TextRevision;
            target.CaretOffset = result.NameOffset;
            owner.SelectedDocument = target;
            owner.StatusText = $"Definition: {result.Name} in {target.Title}";
            area.RevealSourceLocation(target, result.NameOffset, () =>
                IsCurrentWorkspace() && ReferenceEquals(owner.SelectedDocument, target) && owner.Documents.Contains(target) &&
                target.TextRevision == targetRevision && target.SourcePath == result.Target.SourcePath);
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
            if (ReferenceEquals(_dotSourcedDefinitionRequest, request))
            {
                _dotSourcedDefinitionRequest = null;
            }
        }

        bool CanApplyReply() => !request.IsCancellationRequested && ReferenceEquals(_dotSourcedDefinitionRequest, request) &&
            IsCurrentWorkspace() && ReferenceEquals(owner.SelectedDocument, caller) &&
            ReferenceEquals(DataContext, caller) && ReferenceEquals(Editor.Document, editorDocument) &&
            Editor.TextArea.IsFocused && Matches(caller, callerSnapshot);
        bool IsCurrentWorkspace() => ReferenceEquals(window.DataContext, owner) &&
            ReferenceEquals(owner.SelectedRunspace, runspace) && !runspace.IsBusy && !runspace.IsDebuggerStopped &&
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
