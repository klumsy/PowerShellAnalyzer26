using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal long DefinitionWorkspaceRevision => Volatile.Read(ref _workspaceOpenRequest);

    internal DocumentTabViewModel? AddVerifiedDefinitionDocument(DotSourcedDefinitionLocation definition)
    {
        var snapshot = definition.Target;
        if (_isDisposing || definition.DiskWitness is null || !Path.IsPathFullyQualified(snapshot.SourcePath) ||
            Documents.Any(document => PathsEqual(document.SourcePath, snapshot.SourcePath)))
        {
            return null;
        }

        // The resolver checked this exact text and all of its dependencies. Reopening the path
        // through the general file reader can pick up a different file and an invalid offset.
        var document = CreateDocumentTab(Path.GetFileName(snapshot.SourcePath), snapshot.Text, snapshot.SourcePath);
        document.CaretOffset = definition.NameOffset;
        Documents.Add(document);
        return document;
    }
}
