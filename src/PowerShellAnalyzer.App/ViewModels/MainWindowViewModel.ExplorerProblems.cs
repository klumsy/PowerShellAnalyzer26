using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private Dictionary<string, int> _explorerParseCounts = new(ExplorerPathComparer);

    internal WorkspaceDiagnosticTarget? CaptureExplorerDiagnosticTarget(FileExplorerItemViewModel item) =>
        item.CanCheckSyntax && CaptureExplorerRow(item) is not null
            ? WorkspaceDiagnosticTarget.Create(WorkspaceFolderPath, item.FullPath, item.IsDirectory) : null;

    private void RefreshExplorerParseCounts()
    {
        if (_isDisposing) return;
        var counts = new Dictionary<string, int>(ExplorerPathComparer);
        var seen = new HashSet<string>(ExplorerPathComparer);
        foreach (var document in Documents)
        {
            if (document.SourcePath is not { } path || !Path.IsPathFullyQualified(path) || !IsPowerShellSource(path) ||
                document.ParseFeedbackRevision != document.TextRevision || document.ParseIssues.Count == 0 ||
                !seen.Add(path)) continue;

            for (string? entry = path; entry is not null; entry = Path.GetDirectoryName(entry))
                counts[entry] = counts.GetValueOrDefault(entry) + document.ParseIssues.Count;
        }
        if (counts.Count == _explorerParseCounts.Count &&
            counts.All(pair => _explorerParseCounts.TryGetValue(pair.Key, out var previous) && previous == pair.Value))
            return;

        _explorerParseCounts = counts;
        foreach (var item in EnumerateFileExplorerItems(FileExplorerItems))
            ApplyExplorerParseCount(item);

        static bool IsPowerShellSource(string path) => Path.GetExtension(path).ToLowerInvariant() is ".ps1" or ".psm1" or ".psd1";
    }

    private void ApplyExplorerParseCount(FileExplorerItemViewModel item) =>
        item.ParseIssueCount = item.CanCheckSyntax ? _explorerParseCounts.GetValueOrDefault(item.FullPath) : 0;
}
