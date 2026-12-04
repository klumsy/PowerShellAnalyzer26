namespace PowerShellAnalyzer.App.ViewModels;

internal sealed class InspectorResultSource(CancellationTokenSource history, int outputIndex, object value)
{
    internal int OutputIndex { get; } = outputIndex;
    internal object Value { get; } = value;

    internal bool IsCurrent(RunspaceTabViewModel runspace) => ReferenceEquals(runspace.ResultHistory, history) &&
        !history.IsCancellationRequested && OutputIndex >= 0 && OutputIndex < runspace.ResultRows.Count &&
        ReferenceEquals(runspace.ResultRows[OutputIndex], Value);
}

public sealed partial class RunspaceTabViewModel
{
    internal InspectorResultSource? CaptureInspectorResultSource(int outputIndex) =>
        outputIndex >= 0 && outputIndex < ResultRows.Count && ResultRows[outputIndex] is { } value
            ? new(ResultHistory, outputIndex, value) : null;

    internal InspectorResultSource? GetInspectedResultSource()
    {
        if (IsBusy || IsDebuggerStopped || IsRetired || InspectionRequest is not null ||
            CurrentInspectorSnapshot is not { IsPreview: false } ||
            SelectedInspectorTarget is not { DebuggerScope: null } selected || !ReferenceEquals(InspectedTarget, selected))
            return null;

        var origin = GetInspectorSourceTarget(selected).ResultSource;
        return origin is not null && origin.IsCurrent(this) ? origin : null;
    }
}
