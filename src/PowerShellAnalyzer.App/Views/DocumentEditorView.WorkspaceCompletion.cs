using System.Collections.Specialized;
using System.ComponentModel;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    private WorkspaceIntelliSenseContext? _workspaceCompletion;

    private WorkspaceIntelliSenseContext? CaptureWorkspaceIntelliSense(
        MainWindowViewModel owner, RunspaceTabViewModel runspace, DocumentTabViewModel caller, string text, int caret,
        Action invalidate)
    {
        // No parser or filesystem work on the UI thread. The runtime resolver
        // proves the import and selects just its exact helper or module snapshot.
        var mightCallScript = PowerShellScriptParseService.MightInvokeWorkspaceScript(text);
        if (!(mightCallScript || PowerShellScriptParseService.MightImportWorkspaceModule(text) ||
              PowerShellScriptParseService.MightReadWorkspaceData(text)) ||
            !Path.IsPathFullyQualified(owner.WorkspaceFolderPath) ||
            caller.SourcePath is not { } callerPath || !Path.IsPathFullyQualified(callerPath) ||
            !IsScript(callerPath) ||
            Path.GetDirectoryName(callerPath) is not { } directory)
        {
            return null;
        }

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var prefix = Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar;
        var workspacePrefix = Path.EndsInDirectorySeparator(owner.WorkspaceFolderPath)
            ? owner.WorkspaceFolderPath : owner.WorkspaceFolderPath + Path.DirectorySeparatorChar;
        var siblings = owner.Documents.Where(document => !ReferenceEquals(document, caller) &&
                document.SourcePath is { } path && (path.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) &&
                    (path.StartsWith(prefix, comparison) || mightCallScript && path.StartsWith(workspacePrefix, comparison)) ||
                    (path.EndsWith(".psm1", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".psd1", StringComparison.OrdinalIgnoreCase)) &&
                    path.StartsWith(workspacePrefix, comparison)))
            .Select(document => (Document: document, Snapshot: new WorkspaceScriptSnapshot(document.SourcePath!, document.Text, document.TextRevision)))
            .ToArray();
        return new WorkspaceIntelliSenseContext(owner, runspace, caller, text, caret, siblings, invalidate);

        static bool IsScript(string path) => path.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".psm1", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class WorkspaceIntelliSenseContext : IDisposable
    {
        private readonly MainWindowViewModel _owner;
        private readonly RunspaceTabViewModel _runspace;
        private readonly DocumentTabViewModel _caller;
        private readonly long _workspaceRevision;
        private readonly (DocumentTabViewModel Document, WorkspaceScriptSnapshot Snapshot)[] _siblings;
        private readonly Action _invalidate;
        private readonly string _workspaceRoot;
        private readonly WorkspaceScriptSnapshot _callerSnapshot;
        private readonly int _caret;
        private readonly IReadOnlyList<WorkspaceScriptSnapshot> _openScripts;

        public WorkspaceIntelliSenseContext(MainWindowViewModel owner, RunspaceTabViewModel runspace,
            DocumentTabViewModel caller, string text, int caret,
            (DocumentTabViewModel Document, WorkspaceScriptSnapshot Snapshot)[] siblings, Action invalidate)
        {
            _owner = owner;
            _runspace = runspace;
            _caller = caller;
            _workspaceRevision = owner.DefinitionWorkspaceRevision;
            _siblings = siblings;
            _invalidate = invalidate;
            _workspaceRoot = owner.WorkspaceFolderPath;
            _callerSnapshot = new(caller.SourcePath!, text, caller.TextRevision);
            _caret = caret;
            _openScripts = siblings.Select(item => item.Snapshot).ToArray();

            owner.PropertyChanged += WorkspaceChanged;
            owner.Documents.CollectionChanged += DocumentsChanged;
            owner.FileExplorerItems.CollectionChanged += ExplorerChanged;
            caller.PropertyChanged += SnapshotChanged;
            foreach (var sibling in siblings)
            {
                sibling.Document.PropertyChanged += SnapshotChanged;
            }
        }

        public WorkspaceCompletionRequest CompletionRequest => new(_workspaceRoot, _callerSnapshot, _caret, _openScripts);
        public WorkspaceSignatureHelpRequest SignatureRequest => new(_workspaceRoot, _callerSnapshot, _caret, _openScripts);

        public bool IsCurrent() => _owner.DefinitionWorkspaceRevision == _workspaceRevision &&
            _owner.WorkspaceFolderPath == _workspaceRoot && ReferenceEquals(_owner.SelectedDocument, _caller) &&
            ReferenceEquals(_owner.SelectedRunspace, _runspace) && !_runspace.IsBusy && !_runspace.IsDebuggerStopped &&
            Matches(_caller, _callerSnapshot) && _siblings.All(item => Matches(item.Document, item.Snapshot));

        private bool Matches(DocumentTabViewModel document, WorkspaceScriptSnapshot snapshot) =>
            _owner.Documents.Contains(document) && document.TextRevision == snapshot.Revision && document.SourcePath == snapshot.SourcePath;

        private void WorkspaceChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(MainWindowViewModel.WorkspaceFolderPath))
            {
                _invalidate();
            }
        }

        private void DocumentsChanged(object? sender, NotifyCollectionChangedEventArgs args) => _invalidate();

        private void ExplorerChanged(object? sender, NotifyCollectionChangedEventArgs args)
        {
            if (_owner.DefinitionWorkspaceRevision != _workspaceRevision)
            {
                _invalidate();
            }
        }

        private void SnapshotChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName is nameof(DocumentTabViewModel.Text) or nameof(DocumentTabViewModel.SourcePath))
            {
                _invalidate();
            }
        }

        public void Dispose()
        {
            _owner.PropertyChanged -= WorkspaceChanged;
            _owner.Documents.CollectionChanged -= DocumentsChanged;
            _owner.FileExplorerItems.CollectionChanged -= ExplorerChanged;
            _caller.PropertyChanged -= SnapshotChanged;
            foreach (var sibling in _siblings)
            {
                sibling.Document.PropertyChanged -= SnapshotChanged;
            }
        }
    }
}
