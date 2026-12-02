namespace PowerShellAnalyzer.Application.Models;

public sealed record PipelineOutputCapture(int TotalOutputs, IReadOnlyList<CapturedPipelineObject> Objects);

public sealed record CapturedPipelineObject(int Number, string TypeName, string TypeLabel, string Preview,
    IReadOnlyList<DebugCapturedLocalMember> Members)
{
    public CapturedOutputShape? ComparableShape { get; init; }
}

public sealed record CapturedOutputShape(bool IsComplete, IReadOnlyList<CapturedOutputField> Fields);

public sealed record CapturedOutputField(string Name, CapturedOutputScalar? Scalar);

public sealed record CapturedOutputScalar(string TypeName, string Text)
{
    public string TypeLabel => TypeName[(TypeName.LastIndexOf('.') + 1)..];
}
