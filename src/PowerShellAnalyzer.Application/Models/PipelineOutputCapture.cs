namespace PowerShellAnalyzer.Application.Models;

public sealed record PipelineOutputCapture(int TotalOutputs, IReadOnlyList<CapturedPipelineObject> Objects);

public sealed record CapturedPipelineObject(int Number, string TypeName, string TypeLabel, string Preview,
    IReadOnlyList<DebugCapturedLocalMember> Members);
