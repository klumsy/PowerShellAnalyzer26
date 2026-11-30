using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal Task<CommandSignatureHelp?> GetSignatureHelpAsync(
        RunspaceTabViewModel runspace, string text, int caret, CancellationToken cancellationToken)
    {
        if (_isDisposing || !ReferenceEquals(SelectedRunspace, runspace) || runspace.IsBusy ||
            runspace.IsDebuggerStopped || string.IsNullOrWhiteSpace(text))
        {
            return Task.FromResult<CommandSignatureHelp?>(null);
        }

        return runspace.Session.GetCommandSignatureHelpAsync(text, caret, cancellationToken);
    }
}
