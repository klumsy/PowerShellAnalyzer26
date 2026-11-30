namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal long DefinitionWorkspaceRevision => Volatile.Read(ref _workspaceOpenRequest);
}
