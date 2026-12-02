using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    internal bool ApplyLocalVariableRename(DocumentTabViewModel target, WorkspaceReplacement.Change change)
    {
        if (!ReferenceEquals(DataContext, target) || Editor.IsReadOnly ||
            Editor.Text != change.Original || target.Text != change.Original) return false;

        using (Editor.Document.RunUpdate())
        {
            foreach (var edit in change.Edits.Reverse())
                Editor.Document.Replace(edit.Offset, edit.Before.Length, edit.After);
        }
        return true;
    }
}
