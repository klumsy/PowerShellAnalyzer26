namespace PowerShellAnalyzer.Application.Models;

public sealed record RegionMatch(int HotkeyNumber, int StartOffset, int EndOffset, string ScriptText);

public readonly record struct RegionResolution(RegionMatch? Match, bool NeedsParse = false);
