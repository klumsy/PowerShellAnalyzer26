namespace PowerShellAnalyzer.Application.Models;

public sealed record OwnedDebuggerSourceCapture(string Text)
{
    public const int CharacterLimit = 128 * 1024;
}
