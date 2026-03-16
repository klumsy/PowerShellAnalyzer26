using System.Buffers;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public sealed class CommandTextEditService : ICommandTextEditService
{
    private static readonly SearchValues<char> TokenSeparators = SearchValues.Create(" \t\r\n|;(){}[]=,");

    public CommandTextEditResult ApplyCompletion(string commandText, CompletionItem completion, int cursorIndex = -1)
    {
        ArgumentNullException.ThrowIfNull(commandText);
        ArgumentNullException.ThrowIfNull(completion);
        ArgumentException.ThrowIfNullOrWhiteSpace(completion.CompletionText);

        var caret = cursorIndex < 0 ? commandText.Length : Math.Clamp(cursorIndex, 0, commandText.Length);
        var start = caret;
        var replacementLength = 0;

        if (completion.ReplacementIndex >= 0)
        {
            start = Math.Clamp(completion.ReplacementIndex, 0, commandText.Length);
            replacementLength = Math.Clamp(completion.ReplacementLength, 0, commandText.Length - start);
        }
        else
        {
            while (start > 0 && !TokenSeparators.Contains(commandText[start - 1]))
            {
                start--;
            }

            replacementLength = caret - start;
        }

        var updated = string.Concat(
            commandText.AsSpan(0, start),
            completion.CompletionText,
            commandText.AsSpan(start + replacementLength));

        return new CommandTextEditResult(updated, start + completion.CompletionText.Length);
    }
}
