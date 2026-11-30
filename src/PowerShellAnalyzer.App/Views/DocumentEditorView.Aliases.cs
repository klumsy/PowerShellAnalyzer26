using System.ComponentModel;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit.Document;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    private CancellationTokenSource? _aliasExpansion;
    private AliasSpaceInput? _aliasSpaceInput;

    internal bool IsAliasExpansionPending => _aliasExpansion is not null;

    private void OnAliasTextEntering(object? sender, TextInputEventArgs e)
    {
        _aliasSpaceInput = e.Text == " " && !e.Handled &&
            Editor.TextArea.IsFocused && Editor.SelectionLength == 0 && !Editor.IsReadOnly &&
            !_completionIsExplicit && !HasSignatureHelp && Editor.CaretOffset > 0 &&
            this.FindAncestorOfType<MainWindow>()?.DataContext is MainWindowViewModel { AutoExpandAliases: true }
            ? new AliasSpaceInput(e, Editor.Document, Editor.Text, Editor.CaretOffset)
            : null;
    }

    private bool MatchesTypedSpace(AliasSpaceInput input) =>
        ReferenceEquals(Editor.Document, input.Document) &&
        Editor.CaretOffset == input.Offset + 1 &&
        input.Document.TextLength == input.Text.Length + 1 &&
        input.Document.GetCharAt(input.Offset) == ' ';

    internal Task ExpandAliasAtCaretAsync()
    {
        DismissCompletion();
        return ExpandAliasAsync();
    }

    private async Task ExpandAliasAsync(AliasSpaceInput? space = null)
    {
        CancelAliasExpansion();
        if (!Editor.TextArea.IsFocused || Editor.SelectionLength != 0 ||
            DataContext is not DocumentTabViewModel document ||
            this.FindAncestorOfType<MainWindow>() is not { DataContext: MainWindowViewModel owner } window ||
            !ReferenceEquals(owner.SelectedDocument, document) ||
            owner.SelectedRunspace is not { } runspace ||
            (space is not null && !owner.AutoExpandAliases))
        {
            return;
        }

        if (runspace.IsBusy || runspace.IsDebuggerStopped)
        {
            if (space is null)
            {
                owner.StatusText = "Alias expansion requires an idle runspace.";
            }
            else
            {
                await ShowCompletionAsync(CompletionTrigger.Typing);
            }

            return;
        }

        using var request = new CancellationTokenSource();
        _aliasExpansion = request;
        owner.PropertyChanged += OnWorkspaceChanged;
        runspace.PropertyChanged += OnRunspaceChanged;
        window.Deactivated += OnWindowChanged;
        window.DataContextChanged += OnWindowChanged;
        var textDocument = Editor.Document;
        var version = textDocument.Version;
        var caret = Editor.CaretOffset;
        try
        {
            // Use the pre-Space snapshot so splitting a longer token cannot create an alias match.
            var expansion = await runspace.Session.GetAliasExpansionAsync(
                space?.Text ?? textDocument.Text, space?.Offset ?? caret, request.Token);
            if (!ReferenceEquals(_aliasExpansion, request) || request.IsCancellationRequested ||
                !Editor.TextArea.IsFocused || Editor.SelectionLength != 0 || Editor.CaretOffset != caret ||
                !ReferenceEquals(Editor.Document, textDocument) ||
                !ReferenceEquals(textDocument.Version, version))
            {
                return;
            }

            if (expansion is not null && (space is null || IsEligibleSpaceExpansion(space, expansion)))
            {
                var alias = textDocument.GetText(expansion.Offset, expansion.Length);
                using (textDocument.RunUpdate())
                {
                    textDocument.Replace(expansion.Offset, expansion.Length, expansion.CommandName);
                    Editor.CaretOffset = space is null
                        ? expansion.Offset + expansion.CommandName.Length
                        : caret - expansion.Length + expansion.CommandName.Length;
                }

                owner.StatusText = $"Expanded {alias} to {expansion.CommandName}.";
            }
            else if (space is null)
            {
                owner.StatusText = "Alias not expanded. Use a bare command in the selected idle runspace.";
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            return;
        }
        catch (InvalidOperationException) when (request.IsCancellationRequested)
        {
            // A session can close while its request is being canceled.
            return;
        }
        finally
        {
            if (ReferenceEquals(_aliasExpansion, request))
            {
                _aliasExpansion = null;
            }

            owner.PropertyChanged -= OnWorkspaceChanged;
            runspace.PropertyChanged -= OnRunspaceChanged;
            window.Deactivated -= OnWindowChanged;
            window.DataContextChanged -= OnWindowChanged;
        }

        if (space is not null)
        {
            // Resolve the alias before asking for normal Space-triggered argument completion.
            await ShowCompletionAsync(CompletionTrigger.Typing);
        }

        void OnWorkspaceChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(MainWindowViewModel.SelectedRunspace) or nameof(MainWindowViewModel.SelectedDocument) ||
                (space is not null && e.PropertyName == nameof(MainWindowViewModel.AutoExpandAliases)))
            {
                request.Cancel();
            }
        }

        void OnRunspaceChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(RunspaceTabViewModel.IsBusy) or nameof(RunspaceTabViewModel.IsDebuggerStopped))
            {
                request.Cancel();
            }
        }

        void OnWindowChanged(object? sender, EventArgs e) => request.Cancel();
    }

    private static bool IsEligibleSpaceExpansion(AliasSpaceInput space, AliasExpansion expansion) =>
        expansion.Offset >= 0 && expansion.Offset < space.Offset && expansion.Length > 1 &&
        expansion.Length == space.Offset - expansion.Offset &&
        !space.Text.AsSpan(expansion.Offset, expansion.Length).Equals("foreach", StringComparison.OrdinalIgnoreCase);

    private void CancelAliasExpansion() => _aliasExpansion?.Cancel();

    private sealed record AliasSpaceInput(TextInputEventArgs Event, TextDocument Document, string Text, int Offset);
}
