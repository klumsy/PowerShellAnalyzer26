namespace PowerShellAnalyzer.Application.Abstractions;

public interface ICommandTextEditService
{
    string ApplyCompletion(string commandText, string completionText, int cursorIndex = -1);
}
