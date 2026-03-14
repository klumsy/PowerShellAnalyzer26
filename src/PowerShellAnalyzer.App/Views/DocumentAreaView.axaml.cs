using Avalonia.Controls;
using Avalonia.VisualTree;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentAreaView : UserControl
{
    public DocumentAreaView()
    {
        InitializeComponent();
    }

    public bool FocusActiveEditor()
    {
        var editorView = this.GetVisualDescendants().OfType<DocumentEditorView>().FirstOrDefault();
        return editorView?.FocusEditor() == true;
    }
}
