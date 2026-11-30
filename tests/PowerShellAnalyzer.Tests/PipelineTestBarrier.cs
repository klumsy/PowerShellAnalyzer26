namespace PowerShellAnalyzer.Tests;

internal sealed class PipelineTestBarrier : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-pipeline-");
    private string ReachedPath => Path.Combine(_directory.FullName, "reached");
    private string ReleasePath => Path.Combine(_directory.FullName, "release");

    public bool IsReached => File.Exists(ReachedPath);
    public bool IsReleased => File.Exists(ReleasePath);

    public string WaitScript => $$"""
        [System.IO.File]::WriteAllText('{{Escape(ReachedPath)}}', '')
        while (-not [System.IO.File]::Exists('{{Escape(ReleasePath)}}')) { Start-Sleep -Milliseconds 25 }
        """;

    public async Task WaitUntilReachedAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        while (!IsReached)
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    public void Release() => File.WriteAllText(ReleasePath, string.Empty);

    public void Dispose() => _directory.Delete(recursive: true);

    private static string Escape(string path) => path.Replace("'", "''", StringComparison.Ordinal);
}
