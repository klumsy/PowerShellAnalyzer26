using Avalonia.Controls;
using Avalonia.Media;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class CompletionCandidateRow : UserControl
{
    private static readonly Dictionary<string, Geometry> Icons = [];

    public CompletionCandidateRow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is CompletionSuggestionViewModel candidate)
            {
                var path = candidate.KindIconPath;
                if (!Icons.TryGetValue(path, out var icon))
                {
                    icon = Geometry.Parse(path);
                    Icons.Add(path, icon);
                }

                CandidateIcon.Data = icon;
            }
            else
            {
                CandidateIcon.Data = null;
            }
        };
    }
}
