namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal async Task DebugSelectionAsync(DocumentTabViewModel document, int offset, int length, Func<bool> stillSelected)
    {
        if (_isDisposing || !ReferenceEquals(SelectedDocument, document) ||
            SelectedRunspace is not { IsBusy: false, IsDebuggerStopped: false, IsStartingProfile: false, IsRetired: false } runspace)
            return;

        var source = GetDebugEntrySource(document);
        var path = GetExecutableSourcePath(document);
        var text = document.Text;
        var revision = document.TextRevision;
        var pathRevision = document.SourcePathRevision;
        var request = Interlocked.Increment(ref _sourceRunIntent);
        var selection = await _scriptParseService.PrepareDebugSelectionAsync(text, path, offset, length).ConfigureAwait(false);

        Task? execution = null;
        await _uiDispatcher.InvokeAsync(() =>
        {
            if (_isDisposing || request != Interlocked.Read(ref _sourceRunIntent) || runspace.IsRetired || runspace.IsBusy ||
                runspace.IsDebuggerStopped || !ReferenceEquals(SelectedRunspace, runspace) ||
                !ReferenceEquals(SelectedDocument, document) || !Documents.Contains(document) || !stillSelected() ||
                document.TextRevision != revision || document.SourcePathRevision != pathRevision || source != GetDebugEntrySource(document))
                return;

            if (selection is null)
            {
                StatusText = "Debug Selection requires complete top-level statements in a valid script without script-level setup.";
                return;
            }

            document.KeepOpen();
            var entry = new DebugEntry(document, path, text, revision, pathRevision, StepAtEntry: true, source,
                BreakOnErrors: runspace.BreakOnErrors, Selection: selection);
            execution = RunAgainstRunspaceAsync(runspace, CreateDebugEntryRequest(runspace, entry,
                $"Debug selection in {document.DisplayTitle}"), debugEntry: entry);
        });
        if (execution is not null)
            await execution.ConfigureAwait(false);
    }
}
