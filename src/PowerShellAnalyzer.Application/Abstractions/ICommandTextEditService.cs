using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface ICommandTextEditService
{
    CommandTextEditResult ApplyCompletion(string commandText, CompletionItem completion, int cursorIndex = -1);
}
