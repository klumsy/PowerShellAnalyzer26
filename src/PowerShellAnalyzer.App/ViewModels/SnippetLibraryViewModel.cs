using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed record SnippetLibraryRow(SnippetDefinition Definition, Guid? PersonalId = null)
{
    public string Name => Definition.Name;
    public string Kind => PersonalId.HasValue ? (Definition.UsesTabStops ? "Personal | Numbered" : "Personal") : "Built-in";
}

public sealed class SnippetLibraryViewModel : ViewModelBase, IDisposable
{
    private readonly SnippetLibraryRow[] _builtIns;
    private readonly string? _seed;
    private readonly Func<CancellationToken, Task<UserSnippetSnapshot>> _load;
    private readonly Func<Guid, IReadOnlyList<UserSnippet>, CancellationToken, Task<UserSnippetSnapshot>> _save;
    private readonly ISnippetExchange _exchange;
    private readonly CancellationTokenSource _lifetime = new();
    private UserSnippetSnapshot? _snapshot;
    private IReadOnlyList<SnippetLibraryRow> _rows = [];
    private SnippetLibraryRow? _selected;
    private string _query = "", _name = "", _description = "", _body = "", _fields = "", _status = "";
    private Guid? _editedId, _removeId;
    private bool _editing, _busy, _closed, _seedApplied;
    private bool _usesTabStops;
    private IReadOnlyList<string>? _prefixes;

    internal SnippetLibraryViewModel(IReadOnlyList<SnippetDefinition> builtIns, string? seed,
        Func<CancellationToken, Task<UserSnippetSnapshot>> load,
        Func<Guid, IReadOnlyList<UserSnippet>, CancellationToken, Task<UserSnippetSnapshot>> save, ISnippetExchange exchange)
    {
        _builtIns = builtIns.Select(item => new SnippetLibraryRow(item)).ToArray();
        _seed = seed;
        _load = load;
        _save = save;
        _exchange = exchange;
        RebuildRows();
    }

    public IReadOnlyList<SnippetLibraryRow> Rows => _rows;
    public SnippetLibraryRow? Selected
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value)) return;
            _removeId = null;
            if (!_editing) SetEditor(value?.Definition);
            RefreshActions();
        }
    }
    public string Query
    {
        get => _query;
        set
        {
            if (SetProperty(ref _query, value ?? "")) RebuildRows();
        }
    }
    public string Name { get => _name; set => SetDraft(ref _name, value, nameof(Name)); }
    public string Description { get => _description; set => SetDraft(ref _description, value, nameof(Description)); }
    public string Body { get => _body; set => SetDraft(ref _body, value, nameof(Body)); }
    public string Fields { get => _fields; set => SetDraft(ref _fields, value, nameof(Fields)); }
    public bool UsesTabStops
    {
        get => _usesTabStops;
        set
        {
            if (!CanType || !SetProperty(ref _usesTabStops, value)) return;
            RefreshActions();
        }
    }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string ValidationText => _editing ? DraftError() ?? "Ready to save." : "";
    public string DetailsHeading => _editing ? (_editedId.HasValue ? "Edit personal snippet" : "New personal snippet") :
        Selected is { } entry ? $"{entry.Kind} snippet" : "No snippet selected";
    public string RemovePrompt => _removeId.HasValue && Selected is { } entry ? $"Delete {entry.Name}?" : "";
    public bool IsEditing => _editing;
    public bool CanBrowse => !_busy && !_editing && !_closed;
    public bool CanNew => CanBrowse && _snapshot is not null;
    public bool CanEdit => CanNew && Selected?.PersonalId is not null;
    public bool CanCopy => CanNew && Selected is not null;
    public bool CanImport => CanNew && !_removeId.HasValue;
    public bool CanExport => CanImport && _snapshot?.Entries.Count > 0;
    public bool CanInsert => CanBrowse && Selected is not null && !_removeId.HasValue;
    public bool IsConfirmingDelete => _removeId.HasValue;
    public bool CanSave => _editing && !_busy && !_closed && DraftError() is null;
    public bool CanDiscard => _editing && !_busy && !_closed;
    public bool CanType => _editing && !_busy && !_closed;

    internal async Task LoadAsync()
    {
        if (!CanBrowse) return;
        var existing = Selected;
        await ProcessAsync(async token =>
        {
            _snapshot = await _load(token);
            if (_closed) return;
            RebuildRows(existing);
            Status = $"{_snapshot.Entries.Count} personal, {_builtIns.Length} built-in.";
            if (!_seedApplied && _seed is not null)
            {
                _seedApplied = true;
                StartEdit(new("", "", _seed), null);
            }
        });
    }

    internal void StartNew()
    {
        if (CanNew) StartEdit(null, null);
    }

    internal void StartEditing(bool copy)
    {
        if (Selected is not { } row || (copy ? !CanCopy : !CanEdit)) return;
        var template = copy ? row.Definition with { Name = "" } : row.Definition;
        StartEdit(template, copy ? null : row.PersonalId);
    }

    internal void Discard()
    {
        if (!CanDiscard) return;
        _editing = false;
        _editedId = null;
        SetEditor(Selected?.Definition);
        Status = "Draft discarded.";
        RefreshActions();
    }

    internal async Task SaveAsync()
    {
        if (!CanSave || _snapshot is not { } snapshot) return;
        var draft = Draft();
        var id = _editedId ?? Guid.NewGuid();
        var entry = new UserSnippet(id, draft);
        var entries = snapshot.Entries.Where(item => item.Id != id).Append(entry).ToArray();
        await ProcessAsync(async token =>
        {
            _snapshot = await _save(snapshot.Revision, entries, token);
            if (_closed) return;
            _editing = false;
            _editedId = null;
            SetProperty(ref _query, "", nameof(Query));
            RebuildRows(new(draft, id));
            Status = $"Saved {draft.Name}.";
        });
    }

    internal void AskToDelete()
    {
        if (!CanEdit) return;
        _removeId = Selected!.PersonalId;
        RefreshActions();
    }

    internal void CancelDelete()
    {
        _removeId = null;
        RefreshActions();
    }

    internal async Task DeleteAsync()
    {
        if (!CanEdit || Selected is not { } row || _removeId is not { } id || id != row.PersonalId || _snapshot is not { } snapshot) return;
        await ProcessAsync(async token =>
        {
            _snapshot = await _save(snapshot.Revision, snapshot.Entries.Where(item => item.Id != id).ToArray(), token);
            if (_closed) return;
            _removeId = null;
            RebuildRows();
            Status = $"Deleted {row.Name}.";
        });
    }

    internal async Task ImportAsync(string path, Func<SnippetImportReview, Task<IReadOnlyList<SnippetImportRow>?>> reviewAsync)
    {
        if (!CanImport || _snapshot is not { } snapshot) return;
        await ProcessAsync(async token =>
        {
            var parsed = await _exchange.ReadAsync(path, token);
            if (_closed) return;
            var existing = _builtIns.Select(row => row.Name).Concat(snapshot.Entries.Select(row => row.Definition.Name))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var review = new SnippetImportReview(parsed, existing, UserSnippetSnapshot.MaximumEntries - snapshot.Entries.Count);
            var selected = await reviewAsync(review);
            if (_closed || selected is not { Count: > 0 } || selected.Count > review.Capacity ||
                selected.Distinct().Count() != selected.Count ||
                selected.Any(row => !review.Rows.Contains(row) || !row.CanImport || !row.IsIncluded))
                return;
            var additions = selected.Select(row => new UserSnippet(Guid.NewGuid(), row.Definition!)).ToArray();
            _snapshot = await _save(snapshot.Revision, snapshot.Entries.Concat(additions).ToArray(), token);
            if (_closed) return;
            SetProperty(ref _query, "", nameof(Query));
            RebuildRows(new(additions[0].Definition, additions[0].Id));
            Status = $"Imported {additions.Length} personal snippet(s). Existing snippets were not replaced.";
        });
    }

    internal async Task ExportAsync(string path)
    {
        if (!CanExport || _snapshot is not { } snapshot) return;
        await ProcessAsync(async token =>
        {
            await _exchange.WriteNewAsync(path, snapshot.Entries.Select(row => row.Definition).ToArray(), token);
            if (!_closed) Status = $"Exported {snapshot.Entries.Count} personal snippet(s).";
        });
    }

    internal void ShowTransferError(string message) => Status = message;

    private async Task ProcessAsync(Func<CancellationToken, Task> operation)
    {
        _busy = true;
        RefreshActions();
        var token = _lifetime.Token;
        try { await operation(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            if (!_closed) Status = error.Message;
        }
        finally
        {
            _busy = false;
            if (!_closed) RefreshActions();
        }
    }

    private void StartEdit(SnippetDefinition? template, Guid? id)
    {
        _removeId = null;
        _editing = true;
        _editedId = id;
        SetEditor(template);
        Status = "Save or discard the draft before choosing another snippet.";
        RefreshActions();
    }

    private void SetEditor(SnippetDefinition? definition)
    {
        SetProperty(ref _name, definition?.Name ?? "", nameof(Name));
        SetProperty(ref _description, definition?.Description ?? "", nameof(Description));
        SetProperty(ref _body, definition?.ScriptText ?? "", nameof(Body));
        SetProperty(ref _fields, string.Join("\n", definition?.EditableFields ?? []), nameof(Fields));
        SetProperty(ref _usesTabStops, definition?.UsesTabStops == true, nameof(UsesTabStops));
        _prefixes = definition?.Prefixes;
    }

    private void SetDraft(ref string field, string? value, string property)
    {
        if (_editing && SetProperty(ref field, value ?? "", property)) RefreshActions();
    }

    private SnippetDefinition Draft() => new(Name.Trim(), Description.Trim(), Body,
        UsesTabStops ? null : Fields.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries),
        UsesTabStops, _prefixes);

    private string? DraftError()
    {
        if (_snapshot is null) return "Refresh the personal library before saving.";
        if (_editedId is null && _snapshot.Entries.Count >= UserSnippetSnapshot.MaximumEntries) return "The personal snippet limit was reached.";
        var draft = Draft();
        if (UserSnippetValidation.GetError(draft) is { } error) return error;
        return _builtIns.Any(row => SameName(row.Name)) || _snapshot.Entries.Any(row => row.Id != _editedId && SameName(row.Definition.Name))
            ? "That name is already used by a built-in or personal snippet." : null;

        bool SameName(string name) => string.Equals(name, draft.Name, StringComparison.OrdinalIgnoreCase);
    }

    private void RebuildRows(SnippetLibraryRow? restore = null)
    {
        restore ??= Selected;
        var query = Query.Trim();
        var rows = (_snapshot?.Entries.Select(item => new SnippetLibraryRow(item.Definition, item.Id)) ?? [])
            .Concat(_builtIns).Where(row => row.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                row.Definition.Description.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                row.Definition.Prefixes?.Any(prefix => prefix.Contains(query, StringComparison.OrdinalIgnoreCase)) == true)
            .OrderBy(row => row.PersonalId is null).ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        SetProperty(ref _rows, rows, nameof(Rows));
        Selected = rows.FirstOrDefault(row => restore is not null && (restore.PersonalId is { } id
            ? id == row.PersonalId : ReferenceEquals(row.Definition, restore.Definition))) ?? rows.FirstOrDefault();
    }

    private void RefreshActions()
    {
        foreach (var property in new[] { nameof(IsEditing), nameof(CanBrowse), nameof(CanNew), nameof(CanEdit), nameof(CanCopy), nameof(CanInsert),
            nameof(CanImport), nameof(CanExport), nameof(IsConfirmingDelete), nameof(CanSave), nameof(CanDiscard), nameof(CanType),
            nameof(DetailsHeading), nameof(ValidationText), nameof(RemovePrompt) })
            OnPropertyChanged(property);
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
