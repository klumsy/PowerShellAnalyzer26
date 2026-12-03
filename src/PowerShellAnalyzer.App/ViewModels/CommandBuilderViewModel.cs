using System.Globalization;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

internal sealed class CommandBuilderViewModel(string runspaceName) : ViewModelBase
{
    private static readonly HashSet<string> CommonParameters = new(StringComparer.OrdinalIgnoreCase)
    {
        "Verbose", "Debug", "ErrorAction", "WarningAction", "InformationAction", "ProgressAction", "ErrorVariable",
        "WarningVariable", "InformationVariable", "OutVariable", "OutBuffer", "PipelineVariable"
    };

    private string _commandName = "";
    private string _status = "Enter a loaded command or alias to see its parameter sets.";
    private CommandSignatureSet? _selectedSet;
    private bool _isWorking;
    private bool _showCommonParameters;
    private bool _canApply;
    private string _preview = "";
    private readonly Dictionary<CommandSignatureSet, CommandBuilderField[]> _draftSets = new(ReferenceEqualityComparer.Instance);

    public string RunspaceName { get; } = runspaceName;
    public string CommandName
    {
        get => _commandName;
        set
        {
            if (SetProperty(ref _commandName, value ?? ""))
                SetSignature(null, "Load the command to show its parameter sets.");
        }
    }

    public CommandSignatureHelp? Signature { get; private set; }
    public IReadOnlyList<CommandSignatureSet> ParameterSets => Signature?.Signatures ?? [];
    public string ResolvedCommand => Signature is { } signature
        ? string.IsNullOrEmpty(signature.ModuleName) ? signature.CommandName : $"{signature.CommandName}  |  {signature.ModuleName}"
        : "Loaded command metadata only";
    public IReadOnlyList<CommandBuilderField> Fields { get; private set; } = [];
    public IEnumerable<CommandBuilderField> VisibleFields => ShowCommonParameters ? Fields : Fields.Where(row => !IsCommon(row));
    public bool HasCommonParameters => Fields.Any(IsCommon);
    public bool HasNoVisibleFields => HasSignature && !VisibleFields.Any();
    public bool HasSignature => Signature is not null;

    public bool ShowCommonParameters
    {
        get => _showCommonParameters;
        set
        {
            if (SetProperty(ref _showCommonParameters, value)) NotifyVisibleFields();
        }
    }

    public CommandSignatureSet? SelectedSet
    {
        get => _selectedSet;
        set
        {
            if (!SetProperty(ref _selectedSet, value)) return;
            foreach (var row in Fields) row.PropertyChanged -= OnFieldChanged;
            Fields = value is null ? [] : GetFields(value);
            foreach (var row in Fields) row.PropertyChanged += OnFieldChanged;
            OnPropertyChanged(nameof(Fields));
            OnPropertyChanged(nameof(HasCommonParameters));
            NotifyVisibleFields();
            UpdatePreview();
        }
    }

    public bool IsWorking
    {
        get => _isWorking;
        set
        {
            if (!SetProperty(ref _isWorking, value)) return;
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(CanSubmit));
        }
    }

    public bool CanEdit => !IsWorking;
    public bool CanSubmit => CanEdit && _canApply;
    public string Preview => _preview;
    public string Status => _status;

    public void SetSignature(CommandSignatureHelp? signature, string status)
    {
        SelectedSet = null;
        _draftSets.Clear();
        Signature = signature;
        OnPropertyChanged(nameof(ParameterSets));
        OnPropertyChanged(nameof(HasSignature));
        OnPropertyChanged(nameof(HasNoVisibleFields));
        OnPropertyChanged(nameof(ResolvedCommand));
        if (ParameterSets.Count > 0)
            SelectedSet = ParameterSets[Math.Clamp(signature!.SelectedIndex, 0, ParameterSets.Count - 1)];
        else
            SetStatus(status);
    }

    public void SetStatus(string status) => SetProperty(ref _status, status, nameof(Status));

    private CommandBuilderField[] GetFields(CommandSignatureSet set)
    {
        if (!_draftSets.TryGetValue(set, out var rows))
        {
            rows = set.Parameters.OrderByDescending(parameter => parameter.IsMandatory)
                .ThenBy(parameter => parameter.Name, StringComparer.OrdinalIgnoreCase)
                .Select(parameter => new CommandBuilderField(parameter)).ToArray();
            _draftSets.Add(set, rows);
        }
        return rows;
    }

    private static bool IsCommon(CommandBuilderField row) => !row.IsRequired && CommonParameters.Contains(row.Name);

    private void NotifyVisibleFields()
    {
        OnPropertyChanged(nameof(VisibleFields));
        OnPropertyChanged(nameof(HasNoVisibleFields));
    }

    private void OnFieldChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => UpdatePreview();

    private void UpdatePreview()
    {
        var preview = "";
        string? issue = null;
        if (SelectedSet is not null && Signature?.InvocationName is { } invocation)
        {
            var parts = new List<string> { invocation.Contains('-') ? invocation : $"& '{invocation}'" };
            foreach (var field in Fields)
            {
                if (field.TryFormat(out var argument, out var error) && argument is not null)
                    parts.Add(argument);
                issue ??= error;
            }

            preview = string.Join(' ', parts);
            if (preview.Length > 16_384)
            {
                preview = "";
                issue = "The command exceeds 16,384 characters. Shorten the values.";
            }
        }

        SetProperty(ref _preview, preview, nameof(Preview));
        _canApply = preview.Length != 0 && issue is null;
        OnPropertyChanged(nameof(CanSubmit));
        SetStatus(issue ?? "Review the preview. Loading it does not execute it.");
    }
}

internal sealed class CommandBuilderField(CommandSignatureParameter parameter) : ViewModelBase
{
    private bool _included;
    private string _value = "";
    private string ElementType => IsArray ? parameter.TypeName[..^2] : parameter.TypeName;
    public string Name => parameter.Name;
    public bool IsRequired => parameter.IsMandatory;
    public string TypeLabel => parameter.TypeName + (parameter.IsMandatory ? "  /  Required" : "");
    public string AccessibleName => $"Include {Name}";
    public bool IsSwitch => ElementType == "SwitchParameter" && !IsArray;
    public bool IsArray => parameter.TypeName.EndsWith("[]", StringComparison.Ordinal);
    public bool IsSupported => Name.Length > 0 && (char.IsLetter(Name[0]) || Name[0] == '_') &&
        Name.All(static ch => char.IsLetterOrDigit(ch) || ch == '_') &&
        (IsSwitch || ElementType is "String" or "Boolean" or "Byte" or "SByte" or "Int16" or "UInt16" or
        "Int32" or "UInt32" or "Int64" or "UInt64" or "Single" or "Double" or "Decimal");
    public bool HasValueInput => IsSupported && !IsSwitch;
    public bool IsUnsupported => !IsSupported;
    public string Placeholder => ElementType == "Boolean" ? IsArray ? "true or false, one per line" : "true or false"
        : IsArray ? "One value per line" : "Literal value";

    public bool Included
    {
        get => _included;
        set => SetProperty(ref _included, value && IsSupported);
    }

    public string Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value ?? "") && _value.Length > 0) Included = true;
        }
    }

    internal bool TryFormat(out string? argument, out string? error)
    {
        argument = null;
        error = null;
        if (!Included)
        {
            if (parameter.IsMandatory)
                error = IsSupported ? $"Include a value for -{Name}." : $"-{Name} requires {parameter.TypeName}; write this command in the editor.";
            return error is null;
        }
        if (IsSwitch)
        {
            argument = $"-{Name}";
            return true;
        }
        if (Value.Length > 4_096)
        {
            error = $"-{Name} exceeds 4,096 characters.";
            return false;
        }

        var values = IsArray ? Value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n') : [Value];
        if (values.Length > 64)
        {
            error = $"-{Name} supports up to 64 values.";
            return false;
        }
        var literals = new List<string>(values.Length);
        foreach (var value in values)
        {
            if (value.Any(ch => char.IsControl(ch) && ch != '\t' || ch is '\u2028' or '\u2029') ||
                ElementType != "String" && !IsValidScalar(value))
            {
                error = $"Enter a valid {ElementType} literal for -{Name}.";
                return false;
            }
            literals.Add(ElementType == "Boolean" ? "$" + value.Trim().ToLowerInvariant()
                : $"'{CodeGeneration.EscapeSingleQuotedStringContent(value)}'");
        }
        argument = $"-{Name} " + (IsArray ? $"@({string.Join(", ", literals)})" : literals[0]);
        return true;
    }

    private bool IsValidScalar(string value)
    {
        const NumberStyles integer = NumberStyles.Integer;
        const NumberStyles real = NumberStyles.Float;
        var culture = CultureInfo.InvariantCulture;
        return ElementType switch
        {
            "Boolean" => bool.TryParse(value, out _),
            "Byte" => byte.TryParse(value, integer, culture, out _),
            "SByte" => sbyte.TryParse(value, integer, culture, out _),
            "Int16" => short.TryParse(value, integer, culture, out _),
            "UInt16" => ushort.TryParse(value, integer, culture, out _),
            "Int32" => int.TryParse(value, integer, culture, out _),
            "UInt32" => uint.TryParse(value, integer, culture, out _),
            "Int64" => long.TryParse(value, integer, culture, out _),
            "UInt64" => ulong.TryParse(value, integer, culture, out _),
            "Single" => float.TryParse(value, real, culture, out var single) && float.IsFinite(single),
            "Double" => double.TryParse(value, real, culture, out var dbl) && double.IsFinite(dbl),
            "Decimal" => decimal.TryParse(value, real, culture, out _),
            _ => false
        };
    }
}
