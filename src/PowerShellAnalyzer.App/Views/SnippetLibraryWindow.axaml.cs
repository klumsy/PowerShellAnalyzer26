using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class SnippetLibraryWindow : Window
{
    private SnippetLibraryViewModel? _observedModel;
    private bool _syncingBody;
    private bool _choosingTransfer;
    internal Func<Window, bool, Task<string?>>? ChoosePath { get; init; }

    public SnippetLibraryWindow()
    {
        InitializeComponent();
        SnippetBody.SyntaxHighlighting = PowerShellSyntaxHighlighting.GetDefinition();
        DataContextChanged += (_, _) => ObserveModel();
        SnippetBody.TextChanged += (_, _) =>
        {
            if (!_syncingBody && Model is { CanType: true } model) model.Body = SnippetBody.Text;
        };
        Opened += async (_, _) =>
        {
            if (Model is not { } model) return;
            await model.LoadAsync();
            if (IsVisible) (model.IsEditing ? SnippetName : SnippetQuery).Focus();
        };
        Closed += (_, _) =>
        {
            if (_observedModel is { } model) model.PropertyChanged -= OnModelChanged;
            _observedModel = null;
            Model?.Dispose();
        };
    }

    private SnippetLibraryViewModel? Model => DataContext as SnippetLibraryViewModel;

    private void ObserveModel()
    {
        if (_observedModel is { } previous) previous.PropertyChanged -= OnModelChanged;
        _observedModel = Model;
        if (_observedModel is { } current) current.PropertyChanged += OnModelChanged;
        SyncBody();
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SnippetLibraryViewModel.Body)) SyncBody();
    }

    private void SyncBody()
    {
        var text = Model?.Body ?? string.Empty;
        if (string.Equals(SnippetBody.Text, text, StringComparison.Ordinal)) return;
        _syncingBody = true;
        try
        {
            SnippetBody.Text = text;
            SnippetBody.Document.UndoStack.ClearAll();
        }
        finally { _syncingBody = false; }
    }
    private async void OnRefresh(object? sender, RoutedEventArgs e) { if (Model is { } model) await model.LoadAsync(); }
    private async void OnImport(object? sender, RoutedEventArgs e) => await TransferAsync(export: false);
    private async void OnExport(object? sender, RoutedEventArgs e) => await TransferAsync(export: true);
    private async Task TransferAsync(bool export)
    {
        if (_choosingTransfer || Model is not { } model || ChoosePath is not { } choose ||
            !(export ? model.CanExport : model.CanImport)) return;
        _choosingTransfer = true;
        try
        {
            if (await choose(this, export) is not { } path || !IsVisible || !ReferenceEquals(Model, model)) return;
            if (export) await model.ExportAsync(path);
            else await model.ImportAsync(path, review => new SnippetImportReviewWindow { DataContext = review }
                .ShowDialog<IReadOnlyList<SnippetImportRow>?>(this));
            if (IsVisible) SnippetList.Focus();
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            if (IsVisible) model.ShowTransferError(error.Message);
        }
        finally { _choosingTransfer = false; }
    }
    private void OnNew(object? sender, RoutedEventArgs e) { Model?.StartNew(); SnippetName.Focus(); }
    private void OnEdit(object? sender, RoutedEventArgs e) { Model?.StartEditing(copy: false); SnippetName.Focus(); }
    private void OnCopy(object? sender, RoutedEventArgs e) { Model?.StartEditing(copy: true); SnippetName.Focus(); }
    private void OnDiscard(object? sender, RoutedEventArgs e) { Model?.Discard(); SnippetList.Focus(); }
    private async void OnSave(object? sender, RoutedEventArgs e)
    {
        if (Model is not { } model) return;
        await model.SaveAsync();
        if (IsVisible && !model.IsEditing) SnippetList.Focus();
    }
    private void OnAskDelete(object? sender, RoutedEventArgs e) => Model?.AskToDelete();
    private void OnCancelDelete(object? sender, RoutedEventArgs e) => Model?.CancelDelete();
    private async void OnDelete(object? sender, RoutedEventArgs e) { if (Model is { } model) await model.DeleteAsync(); }
    private void OnInsert(object? sender, RoutedEventArgs e) => TryInsert();
    private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control control && (control is ListBoxItem || control.FindAncestorOfType<ListBoxItem>() is not null)) TryInsert();
    }
    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    private void TryInsert()
    {
        if (Model is { CanInsert: true, Selected.Definition: { } definition }) Close(definition);
    }
}
