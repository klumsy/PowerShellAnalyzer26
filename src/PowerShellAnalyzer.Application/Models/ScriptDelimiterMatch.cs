namespace PowerShellAnalyzer.Application.Models;

public sealed record ScriptDelimiterMatch(int OpenOffset, int CloseOffset, int EndOffset, bool FromOpening)
{
    public int DestinationOffset => FromOpening ? CloseOffset : OpenOffset;
}
