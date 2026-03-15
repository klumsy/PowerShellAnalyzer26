using Avalonia.Controls;

namespace PowerShellAnalyzer.App.Views;

public partial class WorkbenchCenterView : UserControl
{
    public WorkbenchCenterView()
    {
        InitializeComponent();
    }

    public bool FocusActiveEditor() => DocumentArea.FocusActiveEditor();

    public bool FocusCommandEntry() => RunspaceWorkspace.FocusCommandEntry();

    public bool FocusTranscriptHistory(bool latest = false) => RunspaceWorkspace.FocusTranscriptHistory(latest);
}
