using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    private CancellationTokenSource? _signatureHelpRequest;
    private MainWindow? _signatureHelpWindow;
    private MainWindowViewModel? _signatureHelpOwner;
    private RunspaceTabViewModel? _signatureHelpRunspace;
    private CommandSignatureCard? _signatureHelpCard;
    private WorkspaceIntelliSenseContext? _signatureHelpWorkspace;
    private TrackedSignature? _trackedSignature;
    private readonly MethodOpeningSignatureRequest _methodOpeningSignature = new();

    private bool HasSignatureHelp => _signatureHelpRequest is not null || _signatureHelpCard is not null || _methodOpeningSignature.IsPending;
    internal bool IsMethodOpeningSignaturePending => _methodOpeningSignature.IsPending;

    private void WireSignatureHelp()
    {
        Editor.DocumentChanged += (_, _) => DismissSignatureHelp();
        Editor.TextArea.TextView.ScrollOffsetChanged += (_, _) =>
        {
            if (_signatureHelpCard is not null)
            {
                PositionSignatureHelp();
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
            if (!signature.IsRefreshing)
            {
                signature.ShiftSelection(e.Key == Key.PageUp ? -1 : 1);
            }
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

        TrackSignatureOwner(window, owner, runspace);
        await QuerySignatureHelpAsync(document, textDocument, window, owner, runspace, refresh: false);
    }

    private void TrackSignatureOwner(MainWindow window, MainWindowViewModel owner, RunspaceTabViewModel runspace)
    {
        _signatureHelpWindow = window;
        _signatureHelpOwner = owner;
        _signatureHelpRunspace = runspace;
        window.DataContextChanged += OnSignatureHelpWindowChanged;
        window.Deactivated += OnSignatureHelpWindowChanged;
        owner.PropertyChanged += OnSignatureHelpOwnerChanged;
        runspace.PropertyChanged += OnSignatureHelpRunspaceChanged;
    }

    private async Task TryOpenMethodSignatureAsync()
    {
        if (DataContext is not DocumentTabViewModel document || Editor.Document is not { TextLength: <= 131_072 } buffer ||
            !Editor.TextArea.IsFocused || !Editor.TextArea.Selection.IsEmpty ||
            this.FindAncestorOfType<MainWindow>() is not
                { DataContext: MainWindowViewModel { SelectedRunspace: { IsBusy: false, IsDebuggerStopped: false } runspace } owner } window ||
            !ReferenceEquals(owner.SelectedDocument, document))
        {
            return;
        }

        var text = buffer.Text;
        var version = buffer.Version;
        var caret = Editor.CaretOffset;
        if (!MethodOpeningSignatureRequest.HasOpener(text, caret))
        {
            return;
        }
        WorkspaceIntelliSenseContext? workspace = null;
        workspace = CaptureWorkspaceIntelliSense(owner, runspace, document, text, caret, InvalidateWorkspace);
        owner.PropertyChanged += CancelOnContextChange;
        runspace.PropertyChanged += CancelOnContextChange;
        window.Deactivated += CancelOnDeactivated;
        window.DataContextChanged += CancelOnDeactivated;
        try
        {
            var help = await _methodOpeningSignature.QueryAsync(runspace.Session, text, caret, stop: null, editorDraft: true,
                workspace: workspace?.SignatureRequest);
            if (help is null || !Editor.TextArea.IsFocused || !Editor.TextArea.Selection.IsEmpty || !IsEffectivelyVisible ||
                !ReferenceEquals(DataContext, document) || !ReferenceEquals(Editor.Document, buffer) ||
                !ReferenceEquals(buffer.Version, version) || Editor.CaretOffset != caret ||
                !ReferenceEquals(this.FindAncestorOfType<MainWindow>(), window) || !ReferenceEquals(window.DataContext, owner) ||
                !ReferenceEquals(owner.SelectedDocument, document) || !ReferenceEquals(owner.SelectedRunspace, runspace) ||
                runspace.IsBusy || runspace.IsDebuggerStopped || workspace?.IsCurrent() == false)
            {
                return;
            }

            // An unproved opener must not kick out a completion list or an existing signature.
            DismissSignatureHelp();
            DismissCompletion();
            CancelAliasExpansion();
            DismissDataTip();
            TrackSignatureOwner(window, owner, runspace);
            if (help.SourceDiskWitness is not null) _signatureHelpWorkspace = workspace;
            InstallSignatureCard(help, buffer, caret);
            PositionSignatureHelp();
        }
        finally
        {
            owner.PropertyChanged -= CancelOnContextChange;
            runspace.PropertyChanged -= CancelOnContextChange;
            window.Deactivated -= CancelOnDeactivated;
            window.DataContextChanged -= CancelOnDeactivated;
            if (!ReferenceEquals(_signatureHelpWorkspace, workspace)) workspace?.Dispose();
        }

        void InvalidateWorkspace()
        {
            if (workspace is not null && ReferenceEquals(_signatureHelpWorkspace, workspace))
                DismissSignatureHelp();
            else
                _methodOpeningSignature.Cancel();
        }

        void CancelOnDeactivated(object? sender, EventArgs e) => _methodOpeningSignature.Cancel();

        void CancelOnContextChange(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(MainWindowViewModel.SelectedDocument) or nameof(MainWindowViewModel.SelectedRunspace) or
                nameof(RunspaceTabViewModel.IsBusy) or nameof(RunspaceTabViewModel.IsDebuggerStopped))
            {
                _methodOpeningSignature.Cancel();
            }
        }
    }

    private void OnSignatureInputChanged()
    {
        _methodOpeningSignature.Cancel();
        if (_trackedSignature is not { Start.IsDeleted: false } tracked || _syncingFromViewModel ||
            !Editor.TextArea.IsFocused || !Editor.TextArea.Selection.IsEmpty ||
            !ReferenceEquals(Editor.Document, tracked.Buffer) ||
            _signatureHelpCard?.DataContext is not CommandSignatureViewModel signature ||
            DataContext is not DocumentTabViewModel document || _signatureHelpWindow is not { } window ||
            _signatureHelpOwner is not { } owner || _signatureHelpRunspace is not { } runspace)
        {
            DismissSignatureHelp();
            return;
        }

        ReleaseSignatureWorkspace();
        CancelSignatureRequest();
        signature.IsRefreshing = true;
        _ = QuerySignatureHelpAsync(document, tracked.Buffer, window, owner, runspace, refresh: true);
    }

    private async Task QuerySignatureHelpAsync(DocumentTabViewModel document, TextDocument textDocument,
        MainWindow window, MainWindowViewModel owner, RunspaceTabViewModel runspace, bool refresh)
    {
        using var request = new CancellationTokenSource();
        _signatureHelpRequest = request;
        var applied = false;
        try
        {
            if (refresh)
            {
                // A single keystroke can change the text, selection and caret in separate events.
                await Task.Delay(TimeSpan.FromMilliseconds(90), request.Token);
            }
            request.Token.ThrowIfCancellationRequested();

            var version = textDocument.Version;
            var caret = Editor.CaretOffset;
            var text = textDocument.Text;
            var workspace = CaptureWorkspaceIntelliSense(owner, runspace, document, text, caret, DismissSignatureHelp);
            _signatureHelpWorkspace = workspace;
            // Only the workspace resolver can prove the masked directives and bindings.
            if (refresh && _signatureHelpCard?.DataContext is not CommandSignatureViewModel { IsMethodSignature: true } &&
                !await Task.Run(() => PowerShellScriptParseService.CanParseGuardedEditorSource(
                    workspace is null ? text : PowerShellScriptParseService.MaskWorkspaceModulePreamble(text)), request.Token))
            {
                return;
            }
            request.Token.ThrowIfCancellationRequested();
            var help = workspace is null
                ? await runspace.Session.GetEditorCommandSignatureHelpAsync(text, caret, request.Token)
                : await runspace.Session.GetEditorCommandSignatureHelpAsync(workspace.SignatureRequest, request.Token);
            if (help?.SourceDiskWitness is { } witness && !await witness.IsCurrentAsync(request.Token))
                return;
            // The request is the generation marker, even if the editor returns to the same state.
            if (help is not { Signatures.Count: > 0 } ||
                !ReferenceEquals(_signatureHelpRequest, request) || request.IsCancellationRequested ||
                !Editor.TextArea.IsFocused || !IsEffectivelyVisible ||
                !ReferenceEquals(this.FindAncestorOfType<MainWindow>(), window) || !ReferenceEquals(window.DataContext, owner) ||
                !ReferenceEquals(DataContext, document) || !ReferenceEquals(owner.SelectedDocument, document) ||
                !ReferenceEquals(owner.SelectedRunspace, runspace) || runspace.IsBusy || runspace.IsDebuggerStopped ||
                !ReferenceEquals(Editor.Document, textDocument) ||
                !ReferenceEquals(textDocument.Version, version) || Editor.CaretOffset != caret ||
                workspace?.IsCurrent() == false)
            {
                return;
            }

            if (help.Source is not (CommandSignatureSource.DotSourcedDraft or CommandSignatureSource.DotSourcedDisk or
                CommandSignatureSource.LocalModuleDraft or CommandSignatureSource.LocalModuleDisk or
                CommandSignatureSource.LocalScriptDraft or CommandSignatureSource.LocalScriptDisk))
            {
                ReleaseSignatureWorkspace();
            }
            var invocation = help.InvocationName ?? help.CommandName;
            if (refresh)
            {
                if (_trackedSignature is not { Start.IsDeleted: false } tracked ||
                    tracked.Start.Offset != help.InvocationStartOffset ||
                    !string.Equals(tracked.Name, invocation, StringComparison.OrdinalIgnoreCase) ||
                    _signatureHelpCard is not { DataContext: CommandSignatureViewModel previous } card)
                {
                    return;
                }
                card.DataContext = previous.WithRefreshedHelp(help);
            }
            else
            {
                InstallSignatureCard(help, textDocument, caret);
            }
            applied = true;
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
                if (!applied)
                {
                    DismissSignatureHelp(cancelOpening: false);
                }
            }
        }
    }

    private void InstallSignatureCard(CommandSignatureHelp help, TextDocument buffer, int caret)
    {
        if (help.InvocationStartOffset is int start && start >= 0 && start <= caret && start < buffer.TextLength)
        {
            var anchor = buffer.CreateAnchor(start);
            anchor.MovementType = AnchorMovementType.AfterInsertion;
            _trackedSignature = new(buffer, anchor, help.InvocationName ?? help.CommandName);
        }
        var card = new CommandSignatureCard { DataContext = new CommandSignatureViewModel(help), Focusable = false };
        _signatureHelpCard = card;
        card.SizeChanged += OnSignatureHelpSizeChanged;
        SignatureHelpOverlay.Children.Add(card);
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

    private void DismissSignatureHelp() => DismissSignatureHelp(cancelOpening: true);

    private void DismissSignatureHelp(bool cancelOpening)
    {
        if (cancelOpening)
        {
            _methodOpeningSignature.Cancel();
        }
        _trackedSignature = null;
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

        CancelSignatureRequest();
    }

    private void CancelSignatureRequest()
    {
        var request = _signatureHelpRequest;
        _signatureHelpRequest = null;
        request?.Cancel();
    }

    private void ReleaseSignatureWorkspace()
    {
        _signatureHelpWorkspace?.Dispose();
        _signatureHelpWorkspace = null;
    }

    private sealed record TrackedSignature(TextDocument Buffer, TextAnchor Start, string Name);
}
