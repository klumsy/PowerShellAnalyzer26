using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal long DefinitionWorkspaceRevision => Volatile.Read(ref _workspaceOpenRequest);

    internal DocumentTabViewModel? AddVerifiedDefinitionDocument(DotSourcedDefinitionLocation definition)
    {
        if (definition.DiskWitness is null)
        {
            return null;
        }
        return OpenVerifiedDefinition(definition.Target, definition.NameOffset, reuseExactOpenDocument: false);
    }

    internal DocumentTabViewModel? OpenVerifiedLoadedDefinition(LoadedDefinitionLocation definition) =>
        OpenVerifiedDefinition(definition.Target, definition.NameOffset, reuseExactOpenDocument: true);

    internal DocumentTabViewModel? OpenVerifiedModuleDefinition(WorkspaceModuleDefinitionLocation definition) =>
        OpenVerifiedDefinition(definition.Target, definition.NameOffset, reuseExactOpenDocument: definition.IsLoaded);

    internal DocumentTabViewModel? OpenVerifiedWorkspaceScript(WorkspaceScriptDefinitionLocation definition) =>
        OpenVerifiedDefinition(definition.Target, definition.Offset, reuseExactOpenDocument: false);

    private DocumentTabViewModel? OpenVerifiedDefinition(WorkspaceScriptSnapshot snapshot, int nameOffset, bool reuseExactOpenDocument)
    {
        if (_isDisposing || !Path.IsPathFullyQualified(snapshot.SourcePath))
        {
            return null;
        }
        if (Documents.FirstOrDefault(document => PathsEqual(document.SourcePath, snapshot.SourcePath)) is { } open)
        {
            return reuseExactOpenDocument && open.Text == snapshot.Text ? open : null;
        }

        // The resolver checked this exact text and all of its dependencies. Reopening the path
        // through the general file reader can pick up a different file and an invalid offset.
        var document = CreateDocumentTab(Path.GetFileName(snapshot.SourcePath), snapshot.Text, snapshot.SourcePath);
        document.CaretOffset = nameOffset;
        Documents.Add(document);
        return document;
    }
}
