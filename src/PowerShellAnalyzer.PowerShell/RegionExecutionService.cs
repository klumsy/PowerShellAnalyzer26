using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed class RegionExecutionService : IRegionExecutionService
{
    public Task<RegionResolution> ResolveAsync(string scriptText, int hotkeyNumber,
        IReadOnlyList<ScriptFold>? currentFolds, CancellationToken cancellationToken = default) =>
        Task.Run(() => Resolve(scriptText, hotkeyNumber, currentFolds, cancellationToken), cancellationToken);

    private static RegionResolution Resolve(string source, int hotkeyNumber, IReadOnlyList<ScriptFold>? folds,
        CancellationToken token)
    {
        if (hotkeyNumber is < 1 or > 9)
        {
            return default;
        }

        if (folds is null)
        {
            // Do not resolve modules or assemblies merely to find where an explicitly selected region ends.
            if (PowerShellScriptParseService.ParseGuardedEditorSource(source, out var tokens, out _) is null)
            {
                return new(null, NeedsParse: true);
            }
            folds = PowerShellScriptParseService.FindFolds(source, tokens, token);
        }

        var marker = $"#region @{hotkeyNumber}";
        foreach (var fold in folds)
        {
            token.ThrowIfCancellationRequested();
            if (fold is not { Kind: ScriptFoldKind.Region, StartOffset: >= 0 } ||
                fold.EndOffset <= fold.StartOffset || fold.EndOffset > source.Length ||
                !fold.Title.StartsWith(marker, StringComparison.OrdinalIgnoreCase) ||
                fold.Title.Length > marker.Length && !char.IsWhiteSpace(fold.Title[marker.Length]))
            {
                continue;
            }

            return new(new(hotkeyNumber, fold.StartOffset, fold.EndOffset, source[fold.StartOffset..fold.EndOffset]));
        }
        return default;
    }
}
