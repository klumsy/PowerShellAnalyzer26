using System.Globalization;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class PropertyEntryViewModel : ViewModelBase
{
    private readonly Func<object?, string?>? _commitValue;
    private readonly Type? _valueType;
    private string _displayValue;
    private string _editableText;
    private bool _boolValue;
    private string? _selectedEnumOption;
    private string _errorText = string.Empty;
    private bool _isEditing;

    public PropertyEntryViewModel(
        string name,
        string displayValue,
        string typeName,
        bool isEditable = false,
        Type? valueType = null,
        IReadOnlyList<string>? enumOptions = null,
        Func<object?, string?>? commitValue = null)
    {
        Name = name;
        _displayValue = displayValue;
        _editableText = displayValue;
        TypeName = typeName;
        IsEditable = isEditable && commitValue is not null && valueType is not null;
        _valueType = valueType;
        _commitValue = commitValue;
        EnumOptions = enumOptions ?? Array.Empty<string>();
    }

    public PropertyEntryViewModel(string name, string displayValue)
        : this(name, displayValue, string.Empty)
    {
    }

    public string Name { get; }

    public string TypeName { get; }

    public bool IsEditable { get; }

    public bool IsBooleanEditor => IsEditable && ResolveUnderlyingType(_valueType) == typeof(bool);

    public bool IsEnumEditor => IsEditable && ResolveUnderlyingType(_valueType)?.IsEnum == true;

    public bool IsTextEditor => IsEditable && !IsBooleanEditor && !IsEnumEditor;

    public bool IsReadOnly => !IsEditable;

    public bool SupportsInlineEditor => IsTextEditor || IsEnumEditor;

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

    public IReadOnlyList<string> EnumOptions { get; }

    public string DisplayValue
    {
        get => _displayValue;
        private set => SetProperty(ref _displayValue, value);
    }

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
            if (SetProperty(ref _boolValue, value) && IsBooleanEditor)
            {
                CommitValue(value);
            }
        }
    }

    public string? SelectedEnumOption
    {
        get => _selectedEnumOption;
        set
        {
            if (SetProperty(ref _selectedEnumOption, value) && IsEnumEditor && !string.IsNullOrWhiteSpace(value))
            {
                var enumType = ResolveUnderlyingType(_valueType);
                if (enumType is not null)
                {
                    CommitValue(Enum.Parse(enumType, value, ignoreCase: true));
                }
            }
        }
    }

    public string ErrorText
    {
        get => _errorText;
        private set
        {
            if (SetProperty(ref _errorText, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    public void BeginEdit()
    {
        if (!SupportsInlineEditor)
        {
            return;
        }

        IsEditing = true;
    }

    public void CancelEdit()
    {
        EditableText = DisplayValue;
        ErrorText = string.Empty;
        IsEditing = false;
    }

    public void UpdateCurrentValue(object? rawValue)
    {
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

    public void CommitEditedText()
    {
        if (!IsTextEditor)
        {
            return;
        }

        var targetType = ResolveUnderlyingType(_valueType);
        if (targetType is null)
        {
            return;
        }

        try
        {
            CommitValue(ConvertTextToType(EditableText, targetType));
        }
        catch (Exception exception)
        {
            ErrorText = exception.Message;
        }
    }

    private void CommitValue(object? value)
    {
        if (_commitValue is null)
        {
            return;
        }

        var error = _commitValue(value);
        ErrorText = error ?? string.Empty;
        if (error is null)
        {
            DisplayValue = FormatValue(value);
            EditableText = DisplayValue;
            IsEditing = false;
        }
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
            return Enum.Parse(targetType, text, ignoreCase: true);
        }

        if (targetType == typeof(char))
        {
            return string.IsNullOrEmpty(text) ? throw new FormatException("Value cannot be empty.") : text[0];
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
