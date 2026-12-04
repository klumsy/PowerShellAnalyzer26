using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class OutputHistoryViewModel : ViewModelBase
{
    private RecordedPipelineOutput? _selectedRun;
    private CapturedPipelineObject? _selectedObject;
    private DebugCapturedLocalMember? _selectedMember;
    private readonly Func<RecordedPipelineOutput, bool>? _canRevealCommand;

    internal OutputHistoryViewModel(string runspace, IReadOnlyList<RecordedPipelineOutput> runs,
        Func<RecordedPipelineOutput, bool>? canRevealCommand = null)
    {
        Runspace = runspace;
        Runs = runs;
        _canRevealCommand = canRevealCommand;
        SelectedRun = runs.FirstOrDefault();
    }

    public string Runspace { get; }
    public IReadOnlyList<RecordedPipelineOutput> Runs { get; }
    public bool CanCompareRuns => Runs.Count > 1;
    public bool HasCommandNavigation => _canRevealCommand is not null;
    public bool CanRevealCommand => SelectedRun is { } run && _canRevealCommand?.Invoke(run) == true;

    public RecordedPipelineOutput? SelectedRun
    {
        get => _selectedRun;
        set
        {
            if (SetProperty(ref _selectedRun, value))
            {
                SelectedObject = value?.Capture.Objects.FirstOrDefault();
                OnPropertyChanged(nameof(CanRevealCommand));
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
