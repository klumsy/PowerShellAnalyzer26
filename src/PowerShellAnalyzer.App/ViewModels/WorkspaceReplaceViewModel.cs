using System.ComponentModel;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class WorkspaceReplacementFile : ViewModelBase
{
    private bool _included = true;

    internal WorkspaceReplacementFile(string fullPath, string relativePath, WorkspaceReplacementBuffer? buffer,
        WorkspaceReplacement.Change change, bool canExclude = true)
    {
        FullPath = fullPath;
        RelativePath = relativePath;
        Buffer = buffer;
        Change = change;
        CanExclude = canExclude;
    }

    internal WorkspaceReplacementBuffer? Buffer { get; }
    internal WorkspaceReplacement.Change Change { get; }
    public string FullPath { get; }
    public string RelativePath { get; }
    public int Count => Change.Edits.Count;
    public string Subtitle => $"{Count} change{(Count == 1 ? string.Empty : "s")} / " +
        (Buffer is null ? "Unopened file" : Buffer.Buffer.IsDirty ? "Open draft" : "Open tab");
    public IReadOnlyList<WorkspaceReplacement.PreviewLine> Lines => Change.Lines;
    public bool CanExclude { get; }
    public bool Included { get => _included; set { if (CanExclude) SetProperty(ref _included, value); } }
}

internal enum WorkspaceEditMode { ReplaceInFiles, RenameSymbol, RenameLocalVariable }

public sealed class WorkspaceReplaceViewModel : ViewModelBase, IDisposable
{
    private const int MaximumSelectedFiles = 40;
    private readonly Func<string, string, bool, bool, WorkspaceSearchPathFilter?, CancellationToken, Task<WorkspaceReplacementReview>> _review;
    private readonly Func<IReadOnlyList<WorkspaceReplacementFile>, CancellationToken, Task<string?>> _apply;
    private readonly Func<bool> _isCurrent;
    private CancellationTokenSource? _operation;
    private IReadOnlyList<WorkspaceReplacementFile> _files = [];
    private WorkspaceReplacementFile? _selected;
    private string _query = "", _replacement = "", _status = "Enter text or a pattern and review the changes before editing.";
    private string _filePatterns = "";
    private WorkspaceSearchPathFilter? _fileFilter;
    private string? _fileFilterError;
    private bool _matchCase, _useRegex, _closed;

    internal WorkspaceReplaceViewModel(string root,
        Func<string, string, bool, bool, WorkspaceSearchPathFilter?, CancellationToken, Task<WorkspaceReplacementReview>> review,
        Func<IReadOnlyList<WorkspaceReplacementFile>, CancellationToken, Task<string?>> apply, Func<bool> isCurrent,
        WorkspaceEditMode mode = WorkspaceEditMode.ReplaceInFiles)
    {
        Root = root;
        Scope = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
        if (Scope.Length == 0) Scope = root;
        _review = review;
        _apply = apply;
        _isCurrent = isCurrent;
        Mode = mode;
        if (IsLocalRename) _status = "Enter the new name without the dollar sign.";
        else if (IsRename) _status = "Enter a different name for the function, filter, or parameter at the caret.";
    }

    public string Root { get; }
    private WorkspaceEditMode Mode { get; }
    public bool IsRename => !IsReplaceInFiles;
    public bool IsReplaceInFiles => Mode == WorkspaceEditMode.ReplaceInFiles;
    public bool IsLocalRename => Mode == WorkspaceEditMode.RenameLocalVariable;
    public string Title => IsLocalRename ? "Rename Local Variable" : IsRename ? "Rename Symbol" : "Replace in Files";
    public string Instruction => Mode switch
    {
        WorkspaceEditMode.RenameLocalVariable => "Review edits to one function in the active draft. No code runs and no files are saved.",
        WorkspaceEditMode.RenameSymbol => "Review the declaration and verified callers together. Changes stay in editor drafts until you save.",
        _ => "Review replacements before editing. No files are saved until you choose Save or Save All."
    };
    public string NamePlaceholder => IsLocalRename ? "New local variable name" : "New symbol name";
    public string ApplyLabel => IsLocalRename ? "Apply to Draft" : "Apply to Drafts";
    public int PreviewColumn => IsLocalRename ? 0 : 1;
    public int PreviewColumnSpan => IsLocalRename ? 2 : 1;
    public string Scope { get; }
    public string Query { get => _query; set { if (SetProperty(ref _query, value ?? "")) ResetReview(); } }
    public string Replacement { get => _replacement; set { if (SetProperty(ref _replacement, value ?? "")) ResetReview(); } }
    public bool MatchCase { get => _matchCase; set { if (SetProperty(ref _matchCase, value)) ResetReview(); } }
    public bool UseRegex
    {
        get => _useRegex;
        set
        {
            if (!IsReplaceInFiles || !SetProperty(ref _useRegex, value)) return;
            OnPropertyChanged(nameof(QueryPlaceholder));
            OnPropertyChanged(nameof(ReplacementPlaceholder));
            ResetReview();
        }
    }
    public string QueryPlaceholder => UseRegex ? "Find regular expression" : "Find literal text";
    public string ReplacementPlaceholder => UseRegex ? "Replace with (e.g. $1 or ${name})" : "Replace with (empty deletes)";
    public string FilePatterns
    {
        get => _filePatterns;
        set
        {
            if (!IsReplaceInFiles || !SetProperty(ref _filePatterns, value ?? "")) return;
            WorkspaceSearchPathFilter.TryParse(_filePatterns, out _fileFilter, out _fileFilterError);
            OnPropertyChanged(nameof(HasFilePatterns));
            ResetReview();
        }
    }
    public bool HasFilePatterns => FilePatterns.Length != 0;
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public IReadOnlyList<WorkspaceReplacementFile> Files => _files;
    public WorkspaceReplacementFile? SelectedFile { get => _selected; set => SetProperty(ref _selected, value); }
    public bool IsBusy => _operation is not null;
    public bool CanReview => !_closed && !IsBusy && WorkspaceReplacement.IsValidReplacement(Replacement) &&
        (IsRename ? !string.IsNullOrWhiteSpace(Replacement) : _fileFilterError is null && Query.Length <= 256 && !string.IsNullOrWhiteSpace(Query) &&
         Query.AsSpan().IndexOfAny('\r', '\n', '\0') < 0);
    public bool CanApply => !_closed && !IsBusy && SelectedCount is > 0 and <= MaximumSelectedFiles;
    public bool HasFiles => Files.Count > 0;
    public string SelectionSummary => !HasFiles ? "No preview yet" : SelectedCount > MaximumSelectedFiles
        ? IsRename ? $"This rename exceeds the {MaximumSelectedFiles}-file batch limit." : $"Select at most {MaximumSelectedFiles} files per batch."
        : IsLocalRename ? $"{Files[0].Count} edits in this draft"
        : IsRename ? $"{Files.Sum(file => file.Count)} verified edits in {Files.Count} files"
        : ReplacementSelectionSummary();

    private int SelectedCount => Files.Count(file => file.Included);

    private string ReplacementSelectionSummary()
    {
        var changes = Files.Where(file => file.Included).Sum(file => file.Count);
        return $"{changes} {(changes == 1 ? "change" : "changes")} in {SelectedCount} of {Files.Count} {(Files.Count == 1 ? "file" : "files")}";
    }

    internal async Task ReviewAsync()
    {
        if (!CanReview || !_isCurrent()) return;
        SetFiles([]);
        Status = IsLocalRename ? "Checking local variable scope..." :
            IsRename ? "Verifying declarations and calls..." : "Reviewing workspace matches...";
        await RunAsync(async token =>
        {
            var review = await _review(Query, Replacement, MatchCase, UseRegex, _fileFilter, token);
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
        Status = IsLocalRename ? "Rechecking the draft..." : "Rechecking the selected files...";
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
        Status = _fileFilterError ?? (IsRename ? "Review the edits for the current name." :
            "Review the current text and file scope before editing.");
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
