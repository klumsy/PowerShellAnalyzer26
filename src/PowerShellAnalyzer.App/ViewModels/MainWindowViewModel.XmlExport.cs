namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal Task WriteXmlExportAsync(string path, string text, CancellationToken token) =>
        _workspaceFileService.CreateNewTextAsync(path, text, token);
}
