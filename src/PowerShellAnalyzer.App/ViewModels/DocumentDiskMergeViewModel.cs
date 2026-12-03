using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class DocumentDiskMergeViewModel : ViewModelBase, IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Func<CancellationToken, Task<WorkspaceDocumentText?>> _readDisk;
    private readonly Func<WorkspaceDocumentText, DocumentTextMerge.Composition, CancellationToken, Task<string?>> _apply;
    private readonly WorkspaceDocumentText _original;
    private readonly string _editor;
    private DocumentTextMerge.Plan? _plan;
    private DocumentTextMerge.Composition? _composition;
    private WorkspaceDocumentText? _disk;
    private string _summary = "Reading the file on disk...";
    private DocumentMergeConflictViewModel? _selected;
    private bool _applying;
    private bool _retired;

    internal DocumentDiskMergeViewModel(string path, WorkspaceDocumentText original, string editor,
        Func<CancellationToken, Task<WorkspaceDocumentText?>> readDisk,
        Func<WorkspaceDocumentText, DocumentTextMerge.Composition, CancellationToken, Task<string?>> apply)
    {
        FilePath = path;
        FileName = Path.GetFileName(path);
        _original = original;
        _editor = editor;
        _readDisk = readDisk;
        _apply = apply;
    }

    public string FilePath { get; }
    public string FileName { get; }
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    public IReadOnlyList<DocumentMergeConflictViewModel> Conflicts { get; private set; } = [];
    public bool HasConflicts => Conflicts.Count > 0;
    public bool HasPreview => _composition is not null;
    public string Preview => _composition?.Text ?? string.Empty;
    public string PreviewNotice => _plan is null ? "No merge preview is available." : "Resolve all conflicts to preview the merged draft.";
    public bool CanApply => !_applying && !_retired && HasPreview;
    public bool CanResolve => !_applying && !_retired && SelectedConflict is not null;

    public DocumentMergeConflictViewModel? SelectedConflict
    {
        get => _selected;
        set
        {
            if (value is not null && !Conflicts.Contains(value)) return;
            if (SetProperty(ref _selected, value)) OnPropertyChanged(nameof(CanResolve));
        }
    }

    internal async Task PrepareAsync()
    {
        const string tooLarge = "The file or changes exceed the merge limit. The draft and file were not changed.";
        var token = _lifetime.Token;
        try
        {
            if (_original.Text.Length > DocumentTextComparison.CharacterLimit || _editor.Length > DocumentTextComparison.CharacterLimit)
            {
                Summary = tooLarge;
                return;
            }
            var disk = await _readDisk(token);
            token.ThrowIfCancellationRequested();
            if (disk is not null && disk.Text == _original.Text && !disk.HasEncodingChangeFrom(_original))
            {
                Summary = "No outside changes since the last save.";
                return;
            }
            var plan = disk is null ? null : await Task.Run(() => DocumentTextMerge.Review(_original.Text, _editor, disk.Text, token), token);
            token.ThrowIfCancellationRequested();
            if (plan is null)
            {
                Summary = tooLarge;
                return;
            }
            _disk = disk;
            _plan = plan;
            Conflicts = plan.Conflicts.Select((conflict, index) => new DocumentMergeConflictViewModel(index + 1, conflict)).ToArray();
            OnPropertyChanged(nameof(Conflicts));
            OnPropertyChanged(nameof(HasConflicts));
            SelectedConflict = Conflicts.FirstOrDefault();
            RefreshPreview();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (!token.IsCancellationRequested)
                Summary = error is FileNotFoundException or DirectoryNotFoundException ? "The file is missing. Use Save As to keep your draft." :
                    "Could not read the file on disk: " + error.Message;
        }
    }

    internal void Resolve(DocumentTextMerge.Choice choice)
    {
        if (CanResolve && SelectedConflict is { } selected)
        {
            selected.Choose(choice);
            RefreshPreview();
        }
    }

    private void RefreshPreview()
    {
        if (_plan is null) return;
        var choices = Conflicts.Select(row => row.Choice).ToArray();
        var unresolved = choices.Count(choice => choice == DocumentTextMerge.Choice.Unresolved);
        _composition = _plan.Compose(choices);
        var automatic = _plan.AutomaticChanges;
        Summary = $"{automatic} change{(automatic == 1 ? "" : "s")} combined automatically. " + (Conflicts.Count == 0
            ? "No conflicts." : $"{unresolved} of {Conflicts.Count} conflicts unresolved.");
        if (_disk?.HasEncodingChangeFrom(_original) == true)
            Summary += $" Apply also accepts the disk encoding ({WorkspaceDocumentText.EncodingLabel(_disk.Encoding)}).";
        OnPropertyChanged(nameof(HasPreview));
        OnPropertyChanged(nameof(Preview));
        OnPropertyChanged(nameof(PreviewNotice));
        OnPropertyChanged(nameof(CanApply));
    }

    internal async Task<bool> ApplyAsync()
    {
        if (!CanApply || _disk is null || _composition is not { } composition) return false;
        _applying = true;
        Summary = "Rechecking the draft and file on disk...";
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanResolve));
        var token = _lifetime.Token;
        try
        {
            var error = await _apply(_disk, composition, token);
            if (token.IsCancellationRequested) return false;
            if (error is null) return true;
            _retired = true;
            Summary = error;
            return false;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        finally
        {
            _applying = false;
            if (!token.IsCancellationRequested)
            {
                OnPropertyChanged(nameof(CanApply));
                OnPropertyChanged(nameof(CanResolve));
            }
        }
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}

public sealed class DocumentMergeConflictViewModel(int number, DocumentTextMerge.Conflict conflict) : ViewModelBase
{
    public string Location => $"{number}. {conflict.Location}";
    public DocumentTextMerge.Choice Choice { get; private set; }
    public string Label => $"{Location} - {Decision}";
    public string Decision => Choice switch
    {
        DocumentTextMerge.Choice.Editor => "Keep editor",
        DocumentTextMerge.Choice.Disk => "Use disk",
        _ => "Unresolved"
    };
    public string Original => conflict.Original;
    public string Editor => conflict.Editor;
    public string Disk => conflict.Disk;
    public bool IsOriginalEmpty => Original.Length == 0;
    public bool IsEditorEmpty => Editor.Length == 0;
    public bool IsDiskEmpty => Disk.Length == 0;

    internal void Choose(DocumentTextMerge.Choice choice)
    {
        if (Choice == choice) return;
        Choice = choice;
        OnPropertyChanged(nameof(Decision));
        OnPropertyChanged(nameof(Label));
    }
}
