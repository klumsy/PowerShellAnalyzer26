using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private Window? _sourceLineRuleEditor;

    private bool ShowLineBreakpointActions() => DocumentArea.GetActiveEditorView()?.ShowLineBreakpointActionsAtCaret() == true;

    private void OnSourceLineBreakpointActionsClick(object? sender, RoutedEventArgs e) => ShowLineBreakpointActions();

    private void OnStatementBreakpointClick(object? sender, RoutedEventArgs e) => ShowStatementBreakpointAtCaret();

    private bool ShowStatementBreakpointAtCaret()
    {
        if (DocumentArea.GetActiveEditorView() is not { } editor) return false;
        _ = editor.ShowStatementBreakpointAtCaretAsync();
        return true;
    }

    internal async Task ShowSourceLineRuleEditorAsync(MainWindowViewModel owner, MainWindowViewModel.SourceLineBreakpointTarget target,
        bool isTracepoint, BreakpointInfo? expected)
    {
        if (_sourceLineRuleEditor is not null || !IsVisible || !ReferenceEquals(DataContext, owner) ||
            !owner.IsCurrentSourceLineBreakpointTarget(target)) return;

        var column = target.Statement?.Column ?? expected?.Column ?? 0;
        var location = $"{target.Document.Title}:{target.Line}" + (column > 0 ? $":{column}" : string.Empty);
        var path = target.Document.SourcePath;
        Window dialog = isTracepoint
            ? new TracepointWindow(target.Runspace.Name, location, path, expected?.Tracepoint,
                trace => trace is null ? Task.FromResult<string?>(MainWindowViewModel.BreakpointEditorContextChanged) : ApplyAsync(new(Tracepoint: trace)))
            : new BreakpointConditionWindow(target.Runspace.Name, location, path, expected?.Condition, expected?.HitFilter,
                (condition, filter) => ApplyAsync(new(condition, filter)));

        var requestActivation = IsActive;
        _sourceLineRuleEditor = dialog;
        try
        {
            var result = dialog.ShowDialog(this);
            if (requestActivation && dialog.IsVisible && !dialog.IsActive) dialog.Activate();
            await result;
        }
        finally
        {
            if (ReferenceEquals(_sourceLineRuleEditor, dialog)) _sourceLineRuleEditor = null;
        }

        Task<string?> ApplyAsync(EditorLineBreakpointRule rule) => !ReferenceEquals(DataContext, owner) || !IsVisible
            ? Task.FromResult<string?>(MainWindowViewModel.BreakpointEditorContextChanged)
            : expected is null ? owner.AddSourceLineBreakpointAsync(target, rule) : owner.EditSourceLineBreakpointAsync(target, expected, rule);
    }
}
