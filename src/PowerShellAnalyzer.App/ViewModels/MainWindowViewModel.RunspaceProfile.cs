using Avalonia.Threading;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly IRunspaceProfileStore _runspaceProfileStore;

    internal Task<RunspaceStartupProfile> LoadRunspaceProfileAsync(CancellationToken token) =>
        _runspaceProfileStore.LoadAsync(_artifactRoot, token);

    internal async Task<string?> SaveRunspaceProfileAsync(RunspaceStartupProfile profile, CancellationToken token)
    {
        if (profile.Enabled)
        {
            if (string.IsNullOrWhiteSpace(profile.ScriptText)) return "Enter PowerShell source before enabling the profile.";
            var result = await _scriptParseService.ParseAsync(profile.ScriptText, token).ConfigureAwait(false);
            if (result.Issues.FirstOrDefault() is { } issue) return $"Line {issue.Line}, column {issue.Column}: {issue.Message}";
            if (result.HasIncompleteInput) return "Finish the incomplete PowerShell statement before enabling the profile.";
        }
        await _runspaceProfileStore.SaveAsync(_artifactRoot, profile, token).ConfigureAwait(false);
        return null;
    }

    private async Task<(RunspaceStartupProfile Profile, string? Warning)> ReadRunspaceStartupAsync()
    {
        try { return (await LoadRunspaceProfileAsync(default).ConfigureAwait(false), null); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return (RunspaceStartupProfile.Default, $"Runspace startup profile skipped: {error.Message}");
        }
    }

    private async Task InitializePublishedRunspaceAsync(RunspaceTabViewModel runspace)
    {
        if (runspace.PendingStartupProfile is { } script)
        {
            try
            {
                await RunAgainstRunspaceAsync(runspace, new ExecutionRequest(script, DisplayName: "runspace startup profile", AddToHistory: false),
                    startupProfile: true).ConfigureAwait(false);
                return;
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or NotSupportedException)
            {
                await RefreshProvidersAsync(runspace, reportStatus: false).ConfigureAwait(false);
                await RefreshPromptAsync(runspace).ConfigureAwait(false);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    runspace.PendingStartupProfile = null;
                    PublishStartupProfileWarning(runspace, $"Could not start the runspace profile: {error.Message}");
                });
                return;
            }
        }

        await RefreshProvidersAsync(runspace, reportStatus: runspace.StartupProfileWarning is null).ConfigureAwait(false);
        await RefreshPromptAsync(runspace).ConfigureAwait(false);
        if (runspace.StartupProfileWarning is { } warning)
            await Dispatcher.UIThread.InvokeAsync(() => PublishStartupProfileWarning(runspace, warning));
    }

    private void PublishStartupProfileWarning(RunspaceTabViewModel runspace, string warning)
    {
        if (_isDisposing || runspace.IsRetired) return;
        AppendConsoleLine(runspace, warning);
        var entry = new OutputEntryViewModel("warning", warning, null, DateTimeOffset.UtcNow);
        runspace.ConsoleEntries.Add(entry);
        AppendTranscriptEntry(runspace, entry);
        runspace.StatusText = warning;
        if (ReferenceEquals(runspace, SelectedRunspace)) StatusText = warning;
    }

    private static string FormatStartupProfileCompletion(ExecutionSummary result) => result.WasStopped
        ? "Runspace startup profile stopped. Changes already made remain in this session."
        : result.Errors.Count > 0 ? $"Runspace startup profile finished with {result.Errors.Count} error(s). See Console."
        : "Runspace startup profile completed.";
}
