namespace PowerShellAnalyzer.Application.Models;

public sealed record RegionMatch(int HotkeyNumber, int StartLine, int EndLine, string ScriptText);
