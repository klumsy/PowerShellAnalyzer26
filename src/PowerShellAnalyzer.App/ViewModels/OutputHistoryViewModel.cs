using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class OutputHistoryViewModel : ViewModelBase
{
    private RecordedPipelineOutput? _selectedRun;
    private CapturedPipelineObject? _selectedObject;
    private DebugCapturedLocalMember? _selectedMember;

    internal OutputHistoryViewModel(string runspace, IReadOnlyList<RecordedPipelineOutput> runs)
    {
        Runspace = runspace;
        Runs = runs;
        SelectedRun = runs.FirstOrDefault();
    }

    public string Runspace { get; }
    public IReadOnlyList<RecordedPipelineOutput> Runs { get; }
    public bool CanCompareRuns => Runs.Count > 1;

    public RecordedPipelineOutput? SelectedRun
    {
        get => _selectedRun;
        set
        {
            if (SetProperty(ref _selectedRun, value))
            {
                SelectedObject = value?.Capture.Objects.FirstOrDefault();
            }
        }
    }

    public CapturedPipelineObject? SelectedObject
    {
        get => _selectedObject;
        set
        {
            if (SetProperty(ref _selectedObject, value))
            {
                SelectedMember = null;
                OnPropertyChanged(nameof(ValueText));
                OnPropertyChanged(nameof(HasNoMembers));
            }
        }
    }

    public DebugCapturedLocalMember? SelectedMember
    {
        get => _selectedMember;
        set
        {
            if (SetProperty(ref _selectedMember, value)) OnPropertyChanged(nameof(ValueText));
        }
    }

    public string ValueText => SelectedMember?.ValueDetails ?? (SelectedObject is { } output ?
        $"{output.TypeName}\n{output.Preview}" : string.Empty);
    public bool HasNoMembers => SelectedObject is not { Members.Count: > 0 };
}
