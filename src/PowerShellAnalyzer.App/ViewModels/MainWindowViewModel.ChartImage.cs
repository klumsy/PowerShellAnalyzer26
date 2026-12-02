using CommunityToolkit.Mvvm.Input;
using PowerShellAnalyzer.App.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    public IAsyncRelayCommand ExportChartImageCommand { get; }

    private bool CanExportChartImage() => !_isDisposing && ResultsExportInteraction is not null && CanExportChart();

    private async Task ExportChartImageAsync(CancellationToken token)
    {
        if (!CanExportChartImage() || SelectedRunspace is not { CurrentChartProjection: { } projection } runspace ||
            ResultsExportInteraction is not { } interaction) return;

        var chartType = runspace.SelectedChartType;
        var showLegend = runspace.ShowChartLegend;
        var kind = ChartVisualFactory.SelectKind(projection, chartType);
        try
        {
            var path = await interaction.PickChartImageSavePathAsync($"chart-{DateTime.Now:yyyyMMdd-HHmmss}.png");
            if (path is null || token.IsCancellationRequested || !CanReport()) return;
            if (!ReferenceEquals(runspace, SelectedRunspace)) return;
            if (!ReferenceEquals(projection, runspace.CurrentChartProjection) || chartType != runspace.SelectedChartType ||
                showLegend != runspace.ShowChartLegend)
            {
                await ReportArtifactStatusAsync(runspace, "The chart changed while the file picker was open. Export the updated chart again.",
                    isChartExport: true);
                return;
            }
            if (!Path.IsPathFullyQualified(path)) throw new IOException("Choose a local file name.");
            if (!Path.HasExtension(path)) path = Path.ChangeExtension(path, ".png");
            else if (!string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose a .png file name.");

            await ChartPngExporter.WriteAsync(path, projection, kind, showLegend, token);
            if (CanReport())
                await ReportArtifactStatusAsync(runspace, $"Saved chart image to {path}", isChartExport: true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (IsWorkspaceFileError(error) ||
            error is InvalidOperationException or DllNotFoundException or TypeInitializationException)
        {
            if (CanReport())
                await ReportArtifactStatusAsync(runspace, $"Could not save chart image. {error.Message}", isChartExport: true);
        }

        bool CanReport() => !_isDisposing && !token.IsCancellationRequested && Runspaces.Contains(runspace) &&
            ReferenceEquals(ResultsExportInteraction, interaction);
    }
}
