using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit.Rendering;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    private CancellationTokenSource? _signatureHelpRequest;
    private MainWindow? _signatureHelpWindow;
    private MainWindowViewModel? _signatureHelpOwner;
    private RunspaceTabViewModel? _signatureHelpRunspace;
    private CommandSignatureCard? _signatureHelpCard;
    private WorkspaceIntelliSenseContext? _signatureHelpWorkspace;

    private bool HasSignatureHelp => _signatureHelpRequest is not null || _signatureHelpCard is not null;

    private void WireSignatureHelp()
    {
        Editor.DocumentChanged += (_, _) => DismissSignatureHelp();
        Editor.TextArea.TextView.ScrollOffsetChanged += (_, _) =>
        {
            if (_signatureHelpCard is not null)
            {
                DismissSignatureHelp();
            }
        };
        SignatureHelpOverlay.SizeChanged += OnSignatureHelpSizeChanged;
    }

    private bool TryHandleSignatureHelpKey(KeyEventArgs e)
    {
        if (e.Key == Key.Space && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            e.Handled = true;
            _ = ShowSignatureHelpAsync();
            return true;
        }

        if (e.KeyModifiers != KeyModifiers.None)
        {
            return false;
        }

        if (e.Key == Key.Escape && HasSignatureHelp)
        {
            e.Handled = true;
            DismissSignatureHelp();
            return true;
        }

        if (e.Key is Key.PageUp or Key.PageDown &&
            _signatureHelpCard?.DataContext is CommandSignatureViewModel signature)
        {
            e.Handled = true;
            signature.ShiftSelection(e.Key == Key.PageUp ? -1 : 1);
            return true;
        }

        return false;
    }

    private async Task ShowSignatureHelpAsync()
    {
        DismissSignatureHelp();
        DismissCompletion();
        CancelAliasExpansion();
        DismissDataTip();

        if (DataContext is not DocumentTabViewModel document || Editor.Document is not { } textDocument ||
            this.FindAncestorOfType<MainWindow>() is not { } window ||
            window.DataContext is not MainWindowViewModel
                { SelectedRunspace: { IsBusy: false, IsDebuggerStopped: false } runspace } owner ||
            !ReferenceEquals(owner.SelectedDocument, document) || string.IsNullOrWhiteSpace(textDocument.Text))
        {
            return;
        }

        using var request = new CancellationTokenSource();
        _signatureHelpRequest = request;
        _signatureHelpWindow = window;
        _signatureHelpOwner = owner;
        _signatureHelpRunspace = runspace;
        window.DataContextChanged += OnSignatureHelpWindowChanged;
        window.Deactivated += OnSignatureHelpWindowChanged;
        owner.PropertyChanged += OnSignatureHelpOwnerChanged;
        runspace.PropertyChanged += OnSignatureHelpRunspaceChanged;

        var version = textDocument.Version;
        var caret = Editor.CaretOffset;
        var text = textDocument.Text;
        var workspace = CaptureWorkspaceIntelliSense(owner, runspace, document, text, caret, DismissSignatureHelp);
        _signatureHelpWorkspace = workspace;
        try
        {
            var help = workspace is null
                ? await runspace.Session.GetEditorCommandSignatureHelpAsync(text, caret, request.Token)
                : await runspace.Session.GetEditorCommandSignatureHelpAsync(workspace.SignatureRequest, request.Token);
            // The request is the generation marker, even if the editor returns to the same state.
            if (help is not { Signatures.Count: > 0 } ||
                !ReferenceEquals(_signatureHelpRequest, request) || request.IsCancellationRequested ||
                !Editor.TextArea.IsFocused || !IsEffectivelyVisible ||
                !ReferenceEquals(this.FindAncestorOfType<MainWindow>(), window) || !ReferenceEquals(window.DataContext, owner) ||
                !ReferenceEquals(DataContext, document) || !ReferenceEquals(owner.SelectedDocument, document) ||
                !ReferenceEquals(owner.SelectedRunspace, runspace) || !ReferenceEquals(Editor.Document, textDocument) ||
                !ReferenceEquals(textDocument.Version, version) || Editor.CaretOffset != caret ||
                workspace?.IsCurrent() == false)
            {
                return;
            }

            if (help.Source is not (CommandSignatureSource.DotSourcedDraft or CommandSignatureSource.DotSourcedDisk))
            {
                ReleaseSignatureWorkspace();
            }
            _signatureHelpCard = new CommandSignatureCard
            {
                DataContext = new CommandSignatureViewModel(help),
                Focusable = false
            };
            _signatureHelpCard.SizeChanged += OnSignatureHelpSizeChanged;
            SignatureHelpOverlay.Children.Add(_signatureHelpCard);
            PositionSignatureHelp();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (InvalidOperationException) when (request.IsCancellationRequested)
        {
            // The runspace can close while a request is being canceled.
        }
        finally
        {
            if (ReferenceEquals(_signatureHelpRequest, request))
            {
                _signatureHelpRequest = null;
                if (_signatureHelpCard is null)
                {
                    DismissSignatureHelp();
                }
            }
        }
    }

    private void OnSignatureHelpSizeChanged(object? sender, SizeChangedEventArgs e) => PositionSignatureHelp();

    private void PositionSignatureHelp()
    {
        if (_signatureHelpCard is not { } card)
        {
            return;
        }

        const double gap = 4;
        const double maxCardWidth = 440;
        var viewport = SignatureHelpOverlay.Bounds.Size;
        var textView = Editor.TextArea.TextView;
        var caret = Editor.TextArea.Caret.Position;
        var top = textView.GetVisualPosition(caret, VisualYPosition.TextTop) - textView.ScrollOffset;
        var bottom = textView.GetVisualPosition(caret, VisualYPosition.TextBottom) - textView.ScrollOffset;

        if (bottom.Y <= 0 || top.Y >= textView.Bounds.Height ||
            textView.TranslatePoint(top, SignatureHelpOverlay) is not { } above ||
            textView.TranslatePoint(bottom, SignatureHelpOverlay) is not { } below)
        {
            DismissSignatureHelp();
            return;
        }

        var roomAbove = above.Y - 2 * gap;
        var roomBelow = viewport.Height - below.Y - 2 * gap;
        var width = Math.Min(maxCardWidth, viewport.Width - 2 * gap);
        var height = Math.Max(roomAbove, roomBelow);
        if (width <= 0 || height <= 0)
        {
            DismissSignatureHelp();
            return;
        }

        card.MaxWidth = width;
        card.MaxHeight = height;
        card.Measure(new Size(width, height));

        Canvas.SetLeft(card, Math.Clamp(below.X, gap, Math.Max(gap, viewport.Width - card.DesiredSize.Width - gap)));
        Canvas.SetTop(card, card.DesiredSize.Height <= roomBelow || roomBelow >= roomAbove
            ? below.Y + gap
            : above.Y - gap - card.DesiredSize.Height);
    }

    private void OnSignatureHelpWindowChanged(object? sender, EventArgs e) => DismissSignatureHelp();

    private void OnSignatureHelpOwnerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.SelectedDocument) or nameof(MainWindowViewModel.SelectedRunspace))
        {
            DismissSignatureHelp();
        }
    }

    private void OnSignatureHelpRunspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RunspaceTabViewModel.IsBusy) or nameof(RunspaceTabViewModel.IsDebuggerStopped))
        {
            DismissSignatureHelp();
        }
    }

    private void DismissSignatureHelp()
    {
        ReleaseSignatureWorkspace();
        if (_signatureHelpWindow is { } window)
        {
            window.DataContextChanged -= OnSignatureHelpWindowChanged;
            window.Deactivated -= OnSignatureHelpWindowChanged;
            _signatureHelpWindow = null;
        }

        if (_signatureHelpOwner is { } owner)
        {
            owner.PropertyChanged -= OnSignatureHelpOwnerChanged;
            _signatureHelpOwner = null;
        }

        if (_signatureHelpRunspace is { } runspace)
        {
            runspace.PropertyChanged -= OnSignatureHelpRunspaceChanged;
            _signatureHelpRunspace = null;
        }

        if (_signatureHelpCard is { } card)
        {
            _signatureHelpCard = null;
            card.SizeChanged -= OnSignatureHelpSizeChanged;
            SignatureHelpOverlay.Children.Remove(card);
        }

        var request = _signatureHelpRequest;
        _signatureHelpRequest = null;
        request?.Cancel();
    }

    private void ReleaseSignatureWorkspace()
    {
        _signatureHelpWorkspace?.Dispose();
        _signatureHelpWorkspace = null;
    }
}
