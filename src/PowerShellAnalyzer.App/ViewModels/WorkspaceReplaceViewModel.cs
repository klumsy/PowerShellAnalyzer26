using System.ComponentModel;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class WorkspaceReplacementFile : ViewModelBase
{
    private bool _included = true;

    internal WorkspaceReplacementFile(string fullPath, string relativePath, WorkspaceReplacementBuffer? buffer, WorkspaceReplacement.Change change)
    {
        FullPath = fullPath;
        RelativePath = relativePath;
        Buffer = buffer;
        Change = change;
    }

    internal WorkspaceReplacementBuffer? Buffer { get; }
    internal WorkspaceReplacement.Change Change { get; }
    public string FullPath { get; }
    public string RelativePath { get; }
    public int Count => Change.Edits.Count;
    public string Subtitle => $"{Count} change{(Count == 1 ? string.Empty : "s")} / " +
        (Buffer is null ? "Unopened file" : Buffer.Buffer.IsDirty ? "Open draft" : "Open tab");
    public IReadOnlyList<WorkspaceReplacement.PreviewLine> Lines => Change.Lines;
    public bool Included { get => _included; set => SetProperty(ref _included, value); }
}

public sealed class WorkspaceReplaceViewModel : ViewModelBase, IDisposable
{
    private const int MaximumSelectedFiles = 40;
    private readonly Func<string, string, bool, CancellationToken, Task<WorkspaceReplacementReview>> _review;
    private readonly Func<IReadOnlyList<WorkspaceReplacementFile>, CancellationToken, Task<string?>> _apply;
    private readonly Func<bool> _isCurrent;
    private CancellationTokenSource? _operation;
    private IReadOnlyList<WorkspaceReplacementFile> _files = [];
    private WorkspaceReplacementFile? _selected;
    private string _query = "", _replacement = "", _status = "Enter literal text and review the changes before editing.";
    private bool _matchCase, _closed;

    internal WorkspaceReplaceViewModel(string root,
        Func<string, string, bool, CancellationToken, Task<WorkspaceReplacementReview>> review,
        Func<IReadOnlyList<WorkspaceReplacementFile>, CancellationToken, Task<string?>> apply, Func<bool> isCurrent)
    {
        Root = root;
        Scope = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
        if (Scope.Length == 0) Scope = root;
        _review = review;
        _apply = apply;
        _isCurrent = isCurrent;
    }

    public string Root { get; }
    public string Scope { get; }
    public string Query { get => _query; set { if (SetProperty(ref _query, value ?? "")) ResetReview(); } }
    public string Replacement { get => _replacement; set { if (SetProperty(ref _replacement, value ?? "")) ResetReview(); } }
    public bool MatchCase { get => _matchCase; set { if (SetProperty(ref _matchCase, value)) ResetReview(); } }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public IReadOnlyList<WorkspaceReplacementFile> Files => _files;
    public WorkspaceReplacementFile? SelectedFile { get => _selected; set => SetProperty(ref _selected, value); }
    public bool IsBusy => _operation is not null;
    public bool CanReview => !_closed && !IsBusy && Query.Length <= 256 && !string.IsNullOrWhiteSpace(Query) &&
        Query.AsSpan().IndexOfAny('\r', '\n', '\0') < 0 && WorkspaceReplacement.IsValidReplacement(Replacement);
    public bool CanApply => !_closed && !IsBusy && SelectedCount is > 0 and <= MaximumSelectedFiles;
    public bool HasFiles => Files.Count > 0;
    public string SelectionSummary => !HasFiles ? "No preview yet" : SelectedCount > MaximumSelectedFiles
        ? $"Select at most {MaximumSelectedFiles} files per batch."
        : $"{Files.Where(file => file.Included).Sum(file => file.Count)} changes in {SelectedCount} of {Files.Count} files";

    private int SelectedCount => Files.Count(file => file.Included);

    internal async Task ReviewAsync()
    {
        if (!CanReview || !_isCurrent()) return;
        SetFiles([]);
        Status = "Reviewing workspace matches...";
        await RunAsync(async token =>
        {
            var review = await _review(Query, Replacement, MatchCase, token);
            if (!IsCurrent(token)) return false;
            SetFiles(review.Files);
            Status = review.Message;
            return true;
        });
    }

    internal async Task<bool> ApplyAsync()
    {
        if (!CanApply || !_isCurrent()) return false;
        var selected = Files.Where(file => file.Included).ToArray();
        Status = "Rechecking the selected files...";
        return await RunAsync(async token =>
        {
            var error = await _apply(selected, token);
            if (!IsCurrent(token)) return false;
            if (error is null) return true;
            Status = error;
            return false;
        });
    }

    internal void SetAllIncluded(bool included)
    {
        if (IsBusy) return;
        foreach (var file in Files) file.Included = included;
    }

    private async Task<bool> RunAsync(Func<CancellationToken, Task<bool>> action)
    {
        using var operation = new CancellationTokenSource();
        _operation = operation;
        NotifyActions();
        try { return await action(operation.Token); }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { return false; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (IsCurrent(operation.Token)) Status = $"Could not review or apply changes: {error.Message}";
            return false;
        }
        finally
        {
            _operation = null;
            if (!_closed) NotifyActions();
        }
    }

    private bool IsCurrent(CancellationToken token) => !_closed && !token.IsCancellationRequested && _isCurrent();

    private void ResetReview()
    {
        _operation?.Cancel();
        SetFiles([]);
        Status = "Review again to see changes for the current search and replacement text.";
    }

    private void SetFiles(IReadOnlyList<WorkspaceReplacementFile> files)
    {
        foreach (var file in Files) file.PropertyChanged -= OnFileChanged;
        SetProperty(ref _files, files, nameof(Files));
        foreach (var file in Files) file.PropertyChanged += OnFileChanged;
        SelectedFile = Files.FirstOrDefault();
        NotifyActions();
    }

    private void OnFileChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(WorkspaceReplacementFile.Included)) return;
        _operation?.Cancel();
        NotifyActions();
    }

    private void NotifyActions()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanReview));
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(HasFiles));
        OnPropertyChanged(nameof(SelectionSummary));
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _operation?.Cancel();
        foreach (var file in Files) file.PropertyChanged -= OnFileChanged;
    }
}
