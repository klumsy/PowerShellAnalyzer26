using Avalonia.Controls;

namespace PowerShellAnalyzer.App.Views;

public partial class CompletionCandidateDetails : UserControl
{
    public CompletionCandidateDetails()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => DetailsScroller.ScrollToHome();
    }
}
