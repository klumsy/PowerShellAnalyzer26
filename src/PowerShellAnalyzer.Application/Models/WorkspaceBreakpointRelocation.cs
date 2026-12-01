namespace PowerShellAnalyzer.Application.Models;

public sealed record WorkspaceBreakpointRelocation(int Id, string SourcePath, string DestinationPath, bool SuppressBinding);
