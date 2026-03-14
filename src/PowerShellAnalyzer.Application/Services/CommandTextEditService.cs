using System.Buffers;
using PowerShellAnalyzer.Application.Abstractions;

namespace PowerShellAnalyzer.Application.Services;

public sealed class CommandTextEditService : ICommandTextEditService
{
    private static readonly SearchValues<char> TokenSeparators = SearchValues.Create(" \t\r\n|;(){}[]=,");

    public string ApplyCompletion(string commandText, string completionText, int cursorIndex = -1)
    {
        ArgumentNullException.ThrowIfNull(commandText);
        ArgumentException.ThrowIfNullOrWhiteSpace(completionText);

        var caret = cursorIndex < 0 ? commandText.Length : Math.Clamp(cursorIndex, 0, commandText.Length);
        var start = caret;

        while (start > 0 && !TokenSeparators.Contains(commandText[start - 1]))
        {
            start--;
        }

        return string.Concat(commandText.AsSpan(0, start), completionText, commandText.AsSpan(caret));
    }
}
