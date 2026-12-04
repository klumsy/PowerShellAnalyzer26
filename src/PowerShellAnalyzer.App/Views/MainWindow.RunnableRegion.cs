using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private bool _creatingRunnableRegion;

    private async void OnCreateRunnableRegionClick(object? sender, RoutedEventArgs e)
    {
        if (_creatingRunnableRegion || !IsVisible || DataContext is not MainWindowViewModel model) return;
        if (DocumentArea.GetActiveEditorView() is not { } editor || editor.CaptureRunnableRegion() is not { } target)
        {
            model.StatusText = "Select PowerShell code in the active editor to create a runnable region.";
            return;
        }

        var source = target.Document.Text;
        _creatingRunnableRegion = true;
        try
        {
            var analysis = await model.PlanRunnableRegionAsync(source, target.Range);
            if (!IsCurrent()) return;
            if (analysis.Plan is not { } plan)
            {
                model.StatusText = analysis.Status switch
                {
                    RunnableRegionStatus.InvalidSyntax => "Fix PowerShell syntax errors before creating a runnable region.",
                    RunnableRegionStatus.NoFreeKeys => "All nine shortcuts are already assigned in this file.",
                    RunnableRegionStatus.InvalidSelection => "Select complete top-level statements without splitting an existing region.",
                    _ => "This source could not be checked without dependency resolution or exceeds the authoring limit."
                };
                return;
            }

            var dialog = new RunnableRegionWindow(target.Document.Title, plan);
            if (await dialog.ShowDialog<RunnableRegionEdit?>(this) is not { } edit || !IsCurrent()) return;
            var verified = await model.VerifyRunnableRegionAsync(source, edit);
            if (!IsCurrent()) return;
            if (!verified)
                model.StatusText = "The region markers could not be verified. Try a shorter, plain-text title.";
            else if (editor.InsertRunnableRegion(target, edit))
                model.StatusText = $"Created region @{edit.Key}. Press Ctrl+{edit.Key} to run it.";
        }
        finally { _creatingRunnableRegion = false; }

        bool IsCurrent()
        {
            if (!IsVisible || !ReferenceEquals(DataContext, model)) return false;
            if (ReferenceEquals(DocumentArea.GetActiveEditorView(), editor) && editor.CaptureRunnableRegion() == target) return true;
            model.StatusText = "The editor or selection changed. No region was created.";
            return false;
        }
    }
}
