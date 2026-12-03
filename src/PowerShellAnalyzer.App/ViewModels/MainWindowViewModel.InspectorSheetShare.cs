namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal async Task WriteInspectorSheetAsync(string path, InspectorSheetShare sheet, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(path)) throw new IOException("Choose a local file name.");
        var rows = await Task.Run(() => sheet.ToTableRows().ToArray(), token);
        await _workspaceFileService.WriteNewResultsCsvAsync(path, InspectorSheetShare.Columns, rows, token);
    }
}
