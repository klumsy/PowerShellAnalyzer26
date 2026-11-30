namespace PowerShellAnalyzer.Application.Models;

public sealed record FunctionHelpScaffold(int Offset, string Text, int SynopsisOffset, int SynopsisLength);
