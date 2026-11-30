using PowerShellAnalyzer.Application.Abstractions;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly IOwnedScriptDebugLauncher _ownedScriptDebugLauncher;
    private OwnedScriptDebuggerViewModel? _ownedScriptDebugger;

    public OwnedScriptDebuggerViewModel? OwnedScriptDebugger
    {
        get => _ownedScriptDebugger;
        private set => SetProperty(ref _ownedScriptDebugger, value);
    }

    internal bool IsOwnedDebuggerCleanupPending => OwnedScriptDebugger is { IsCleanupPending: true };

    internal Task StopOwnedScriptDebuggerAsync() => OwnedScriptDebugger is { } debugger
        ? StopOwnedScriptDebuggerAsync(debugger)
        : Task.CompletedTask;

    private static async Task StopOwnedScriptDebuggerAsync(OwnedScriptDebuggerViewModel debugger)
    {
        try
        {
            await debugger.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceError("Owned script debugger shutdown: {0}", error);
        }
    }

    internal OwnedScriptDebuggerViewModel? PrepareOwnedScriptDebugger()
    {
        if (_isDisposing)
        {
            return null;
        }

        var previous = OwnedScriptDebugger;
        if (previous is { CanReplace: false })
        {
            return previous;
        }

        if (SelectedDocument is not { IsDirty: false, SourcePath: { } path } document ||
            !Path.IsPathFullyQualified(path) ||
            !string.Equals(Path.GetExtension(path), ".ps1", StringComparison.OrdinalIgnoreCase) ||
            (OperatingSystem.IsWindows() && path.StartsWith(@"\\", StringComparison.Ordinal)) ||
            !string.Equals(document.Text, document.LastSavedText, StringComparison.Ordinal))
        {
            StatusText = "Open a clean, saved local .ps1 file to start the Owned Script Debugger.";
            return null;
        }

        var revision = document.TextRevision;
        var savedText = document.LastSavedText;
        if (previous is not null)
        {
            _ = StopOwnedScriptDebuggerAsync(previous);
        }
        return OwnedScriptDebugger = new OwnedScriptDebuggerViewModel(
            _ownedScriptDebugLauncher, path, savedText,
            () => !_isDisposing && ReferenceEquals(SelectedDocument, document) && Documents.Contains(document) &&
                !document.IsDirty && document.SourcePath == path && document.TextRevision == revision &&
                string.Equals(document.LastSavedText, savedText, StringComparison.Ordinal));
    }
}
