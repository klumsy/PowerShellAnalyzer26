using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class DocumentTabViewModel
{
    private OpenDocumentDiskState _diskState;

    public OpenDocumentDiskState DiskState
    {
        get => _diskState;
        internal set
        {
            if (!SetProperty(ref _diskState, value)) return;
            OnPropertyChanged(nameof(HasExternalDiskState));
            OnPropertyChanged(nameof(CanReviewDiskChange));
            OnPropertyChanged(nameof(CanSaveMissingDocument));
            OnPropertyChanged(nameof(DiskStateMessage));
            OnPropertyChanged(nameof(StateSummary));
        }
    }

    public bool HasExternalDiskState => DiskState is OpenDocumentDiskState.Changed or OpenDocumentDiskState.Missing or OpenDocumentDiskState.Unreadable;
    public bool CanReviewDiskChange => DiskState == OpenDocumentDiskState.Changed;
    public bool CanSaveMissingDocument => DiskState == OpenDocumentDiskState.Missing;
    public string DiskStateMessage => DiskState switch
    {
        OpenDocumentDiskState.Changed => "File changed on disk.",
        OpenDocumentDiskState.Missing => "File is missing on disk.",
        OpenDocumentDiskState.Unreadable => "Could not check the file on disk.",
        _ => string.Empty
    };
}
