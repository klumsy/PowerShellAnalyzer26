using System.Globalization;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class PropertyEntryViewModel : ViewModelBase
{
    private readonly Func<object?, CancellationToken, Task>? _commitValue;
    private readonly Func<CancellationToken, Task>? _refreshAfterCommit;
    private readonly Type? _valueType;
    private object? _committedValue;
    private CancellationTokenSource? _commitCancellation;
    private string _displayValue;
    private string _editableText;
    private bool _boolValue;
    private string? _selectedEnumOption;
    private string _errorText = string.Empty;
    private bool _isEditing;
    private bool _isCommitting;
    private bool _isPinned;
    private bool _canExpandInline;
    private bool _isExpandedInline;
    private bool _isExpandedForInspectorFilter;

    public PropertyEntryViewModel(
        string name,
        string displayValue,
        string typeName,
        bool isEditable = false,
        Type? valueType = null,
        IReadOnlyList<string>? enumOptions = null,
        Func<object?, CancellationToken, Task>? commitValue = null,
        Func<CancellationToken, Task>? refreshAfterCommit = null)
    {
        Name = name;
        CapturedPath = CapturedPropertyPath.Property(CapturedPropertyPath.Root, name);
        _displayValue = displayValue;
        _editableText = displayValue;
        TypeName = typeName;
        IsEditable = isEditable && commitValue is not null && valueType is not null;
        _valueType = valueType;
        _commitValue = commitValue;
        _refreshAfterCommit = refreshAfterCommit;
        var options = enumOptions ?? Array.Empty<string>();
        EnumOptions = IsEnumEditor && !string.IsNullOrWhiteSpace(displayValue) && !options.Contains(displayValue, StringComparer.Ordinal)
            ? [displayValue, .. options]
            : options;
    }

    public PropertyEntryViewModel(string name, string displayValue)
        : this(name, displayValue, string.Empty)
    {
    }

    public string Name { get; }
    internal string CapturedPath { get; }
    internal CapturedInspectionValue? CapturedValue { get; init; }

    public string TypeName { get; }

    public bool IsPinned
    {
        get => _isPinned;
        internal set => SetProperty(ref _isPinned, value);
    }

    public string? Category { get; init; }
    public bool CanExpandInline => _canExpandInline;
    public bool IsExpandedInline => _isExpandedInline;
    public bool CanToggleInlineExpansion => CanExpandInline && !_isExpandedForInspectorFilter;
    public string InlineExpansionLabel => _isExpandedForInspectorFilter ? $"Matches inside {Name}"
        : $"{(IsExpandedInline ? "Collapse" : "Expand")} {Name}";

    internal void SetInlineExpansion(bool canExpand, bool expanded, bool searchExpanded)
    {
        var toggleChanged = SetProperty(ref _canExpandInline, canExpand, nameof(CanExpandInline));
        var expandedChanged = SetProperty(ref _isExpandedInline, expanded, nameof(IsExpandedInline));
        toggleChanged |= _isExpandedForInspectorFilter != searchExpanded;
        _isExpandedForInspectorFilter = searchExpanded;
        if (toggleChanged) OnPropertyChanged(nameof(CanToggleInlineExpansion));
        if (expandedChanged || toggleChanged) OnPropertyChanged(nameof(InlineExpansionLabel));
    }

    public bool HasCapturedCollectionItems { get; init; }
    public string BrowseItemsLabel => $"Browse captured items in {Name}";
    public bool CanEditCollection { get; init; }
    public string EditItemsLabel => $"Edit items in {Name}";

    public bool IsEditable { get; }

    public bool CanReadLive { get; init; }

    public bool IsBooleanEditor => IsEditable && ResolveUnderlyingType(_valueType) == typeof(bool);

    public bool IsEnumEditor => IsEditable && ResolveUnderlyingType(_valueType) is { IsEnum: true } type &&
        !type.IsDefined(typeof(FlagsAttribute), inherit: false);

    public bool IsTextEditor => IsEditable && !IsBooleanEditor && !IsEnumEditor;

    public bool IsReadOnly => !IsEditable;

    public bool SupportsInlineEditor => IsTextEditor || IsEnumEditor;

    public string EditHelp => CanEditCollection ? "Enter browses captured items. Ctrl or Cmd+Enter opens Edit Items."
        : HasCapturedCollectionItems ? "Press Enter to browse captured items in Details."
        : CanReadLive ? "Getter not read. Use Read Selected to evaluate it."
        : IsReadOnly ? "Read-only value" : IsBooleanEditor ? "Toggle with Space" : "Press Enter to edit";

    public bool IsEditing
    {
        get => _isEditing;
        private set
        {
            if (SetProperty(ref _isEditing, value))
            {
                OnPropertyChanged(nameof(IsDisplayCellVisible));
                OnPropertyChanged(nameof(IsTextEditorVisible));
                OnPropertyChanged(nameof(IsEnumEditorVisible));
            }
        }
    }

    public bool IsDisplayCellVisible => !IsBooleanEditor && !IsEditing;

    public bool IsTextEditorVisible => IsTextEditor && IsEditing;

    public bool IsEnumEditorVisible => IsEnumEditor && IsEditing;

    public bool IsCommitting
    {
        get => _isCommitting;
        private set => SetProperty(ref _isCommitting, value);
    }

    public IReadOnlyList<string> EnumOptions { get; }

    public string DisplayValue
    {
        get => _displayValue;
        private set
        {
            if (SetProperty(ref _displayValue, value))
            {
                OnPropertyChanged(nameof(SheetValue));
            }
        }
    }

    public string SheetValue => CanReadLive ? "Not read" : DisplayValue;

    public string Value => DisplayValue;

    public string EditableText
    {
        get => _editableText;
        set => SetProperty(ref _editableText, value);
    }

    public bool BoolValue
    {
        get => _boolValue;
        set
        {
            if (IsBooleanEditor && !IsCommitting && _boolValue != value)
            {
                _ = CommitBooleanAsync(value);
            }
        }
    }

    public string? SelectedEnumOption
    {
        get => _selectedEnumOption;
        set => SetProperty(ref _selectedEnumOption, value);
    }

    public string ErrorText
    {
        get => _errorText;
        private set
        {
            if (SetProperty(ref _errorText, value))
            {
                OnPropertyChanged(nameof(HasError));
                OnPropertyChanged(nameof(ErrorSummary));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);
    public string ErrorSummary => HasError ? $"{Name}: {ErrorText}" : string.Empty;

    public bool BeginEdit()
    {
        if (!SupportsInlineEditor || IsCommitting)
        {
            return false;
        }

        if (!IsEditing)
        {
            ResetDraft();
        }
        IsEditing = true;
        return true;
    }

    public void CancelEdit()
    {
        IsEditing = false;
        _commitCancellation?.Cancel();
        ResetDraft();
    }

    public void UpdateCurrentValue(object? rawValue)
    {
        _committedValue = rawValue;
        DisplayValue = FormatValue(rawValue);
        EditableText = DisplayValue;
        ErrorText = string.Empty;

        if (IsBooleanEditor && rawValue is bool boolValue)
        {
            _boolValue = boolValue;
            OnPropertyChanged(nameof(BoolValue));
        }
        else if (IsEnumEditor && rawValue is not null)
        {
            _selectedEnumOption = rawValue.ToString();
            OnPropertyChanged(nameof(SelectedEnumOption));
        }

        IsEditing = false;
    }

    public async Task<bool> CommitEditAsync()
    {
        if (!IsEditing || IsCommitting || ResolveUnderlyingType(_valueType) is not { } targetType)
        {
            return false;
        }

        var draft = IsEnumEditor ? SelectedEnumOption : EditableText;
        if (draft == DisplayValue)
        {
            CancelEdit();
            return true;
        }

        object? value;
        try
        {
            value = string.IsNullOrEmpty(draft) && Nullable.GetUnderlyingType(_valueType!) is not null
                ? null : ConvertTextToType(draft ?? string.Empty, targetType);
        }
        catch (Exception error) when (error is ArgumentException or FormatException or OverflowException or InvalidCastException)
        {
            ErrorText = targetType.IsDefined(typeof(FlagsAttribute), inherit: false)
                ? "Enter comma-separated flag names or 0." : $"Enter a valid {targetType.Name} value.";
            return false;
        }

        return await CommitValueAsync(value);
    }

    private async Task CommitBooleanAsync(bool value)
    {
        await CommitValueAsync(value);
        OnPropertyChanged(nameof(BoolValue));
    }

    private async Task<bool> CommitValueAsync(object? value)
    {
        if (_commitValue is null || IsCommitting)
        {
            return false;
        }

        if (Equals(value, _committedValue))
        {
            CancelEdit();
            return true;
        }

        using var cancellation = new CancellationTokenSource();
        _commitCancellation = cancellation;
        IsCommitting = true;
        ErrorText = string.Empty;
        try
        {
            await _commitValue(value, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();

            // The setter can coerce or ignore the draft. Only a refreshed snapshot
            // can publish the result; keep the captured value while it is pending.
            IsEditing = false;
            ResetDraft();
            if (_refreshAfterCommit is not null)
            {
                await _refreshAfterCommit(cancellation.Token);
            }
            return !cancellation.IsCancellationRequested;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception error)
        {
            if (!cancellation.IsCancellationRequested)
            {
                ErrorText = error.Message;
            }
            return false;
        }
        finally
        {
            _commitCancellation = null;
            IsCommitting = false;
        }
    }

    private void ResetDraft()
    {
        EditableText = DisplayValue;
        if (IsEnumEditor)
        {
            SelectedEnumOption = _committedValue?.ToString();
        }
        ErrorText = string.Empty;
    }

    private static Type? ResolveUnderlyingType(Type? type) =>
        type is null ? null : Nullable.GetUnderlyingType(type) ?? type;

    private static object? ConvertTextToType(string text, Type targetType)
    {
        if (targetType == typeof(string))
        {
            return text;
        }

        if (targetType == typeof(bool))
        {
            return bool.Parse(text);
        }

        if (targetType.IsEnum)
        {
            if (targetType.IsDefined(typeof(FlagsAttribute), inherit: false) && text.Trim() != "0")
            {
                var names = Enum.GetNames(targetType);
                if (text.Split(',', StringSplitOptions.TrimEntries)
                    .Any(flag => !names.Contains(flag, StringComparer.OrdinalIgnoreCase)))
                {
                    throw new FormatException("Unknown flag.");
                }
            }
            return Enum.Parse(targetType, text, ignoreCase: true);
        }

        if (targetType == typeof(char))
        {
            return text.Length == 1 ? text[0] : throw new FormatException("Enter one character.");
        }

        return Convert.ChangeType(text, targetType, CultureInfo.InvariantCulture);
    }

    private static string FormatValue(object? value) =>
        value switch
        {
            null => string.Empty,
            bool boolValue => boolValue ? "True" : "False",
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty
        };
}
