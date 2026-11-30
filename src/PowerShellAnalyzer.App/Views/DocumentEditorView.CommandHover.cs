using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    private CommandHoverContext? _commandHover;

    private bool HasEditorAssistanceOverlay =>
        _completionWindow is not null || _completionRefresh is not null || HasSignatureHelp;

    private async Task ShowCommandHoverAsync(PointerEventArgs e)
    {
        var textView = Editor.TextArea.TextView;
        var pointer = e.GetCurrentPoint(textView);
        if (_commandHover is not null || HasEditorAssistanceOverlay || ToolTip.GetTip(textView) is not null ||
            pointer.Properties.IsLeftButtonPressed || pointer.Properties.IsRightButtonPressed ||
            pointer.Properties.IsMiddleButtonPressed ||
            DataContext is not DocumentTabViewModel document || Editor.Document is not { } text ||
            this.FindAncestorOfType<MainWindow>() is not { DataContext: MainWindowViewModel owner } window ||
            !ReferenceEquals(owner.SelectedDocument, document) ||
            owner.SelectedRunspace is not { IsBusy: false, IsDebuggerStopped: false } runspace ||
            OffsetAt(pointer.Position) is not { } offset)
        {
            return;
        }

        using var request = new CancellationTokenSource();
        var hover = new CommandHoverContext(window, owner, runspace, request);
        _commandHover = hover;
        window.DataContextChanged += OnCommandHoverWindowChanged;
        window.Deactivated += OnCommandHoverWindowChanged;
        owner.PropertyChanged += OnCommandHoverOwnerChanged;
        runspace.PropertyChanged += OnCommandHoverRunspaceChanged;

        var revision = text.Version;
        var shown = false;
        try
        {
            var synopsis = await runspace.Session.GetEditorCommandSynopsisAsync(text.Text, offset, request.Token);
            if (string.IsNullOrWhiteSpace(synopsis) || !ReferenceEquals(_commandHover, hover) ||
                request.IsCancellationRequested || !IsEffectivelyVisible || !textView.IsPointerOver ||
                HasEditorAssistanceOverlay || ToolTip.GetTip(textView) is not null ||
                !ReferenceEquals(this.FindAncestorOfType<MainWindow>(), window) || !ReferenceEquals(window.DataContext, owner) ||
                !ReferenceEquals(DataContext, document) || !ReferenceEquals(owner.SelectedDocument, document) ||
                !ReferenceEquals(owner.SelectedRunspace, runspace) || runspace.IsBusy || runspace.IsDebuggerStopped ||
                !ReferenceEquals(Editor.Document, text) || !ReferenceEquals(text.Version, revision) ||
                OffsetAt(e.GetPosition(textView)) != offset)
            {
                return;
            }

            ShowEditorHoverTip("EditorCommandSynopsisText", synopsis);
            shown = true;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (InvalidOperationException) when (request.IsCancellationRequested)
        {
            // The runspace can close while the hover is being canceled.
        }
        finally
        {
            hover.Request = null;
            if (ReferenceEquals(_commandHover, hover) && !shown)
            {
                DismissDataTip();
            }
        }

        int? OffsetAt(Point point) =>
            textView.VisualLinesValid && new Rect(textView.Bounds.Size).Contains(point) &&
            textView.GetPositionFloor(point + textView.ScrollOffset) is { } position
                ? text.GetOffset(position.Location)
                : null;
    }

    private void OnCommandHoverWindowChanged(object? sender, EventArgs e) => DismissDataTip();

    private void OnCommandHoverOwnerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.SelectedDocument) or nameof(MainWindowViewModel.SelectedRunspace))
        {
            DismissDataTip();
        }
    }

    private void OnCommandHoverRunspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RunspaceTabViewModel.IsBusy) or nameof(RunspaceTabViewModel.IsDebuggerStopped))
        {
            DismissDataTip();
        }
    }

    private void CancelCommandHover()
    {
        if (_commandHover is not { } hover)
        {
            return;
        }

        _commandHover = null;
        hover.Window.DataContextChanged -= OnCommandHoverWindowChanged;
        hover.Window.Deactivated -= OnCommandHoverWindowChanged;
        hover.Owner.PropertyChanged -= OnCommandHoverOwnerChanged;
        hover.Runspace.PropertyChanged -= OnCommandHoverRunspaceChanged;
        hover.Request?.Cancel();
    }

    private sealed class CommandHoverContext(
        MainWindow window, MainWindowViewModel owner, RunspaceTabViewModel runspace, CancellationTokenSource request)
    {
        public MainWindow Window { get; } = window;
        public MainWindowViewModel Owner { get; } = owner;
        public RunspaceTabViewModel Runspace { get; } = runspace;
        public CancellationTokenSource? Request { get; set; } = request;
    }
}
