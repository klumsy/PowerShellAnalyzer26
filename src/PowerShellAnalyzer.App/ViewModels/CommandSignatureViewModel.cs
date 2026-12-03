using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class CommandSignatureViewModel : ViewModelBase
{
    private readonly CommandSignatureHelp _help;
    private int _selectedIndex;
    private string? _preferredSetName;
    private bool _isRefreshing;

    public CommandSignatureViewModel(CommandSignatureHelp help)
    {
        ArgumentException.ThrowIfNullOrEmpty(help.CommandName);
        if (help.Signatures.Count == 0)
        {
            throw new ArgumentException("At least one parameter set is required.", nameof(help));
        }

        _help = help;
        _selectedIndex = Math.Clamp(help.SelectedIndex, 0, help.Signatures.Count - 1);
        PreviousSetCommand = new RelayCommand(() => ShiftSelection(-1), () => !IsRefreshing && SelectedIndex > 0);
        NextSetCommand = new RelayCommand(() => ShiftSelection(1), () => !IsRefreshing && SelectedIndex + 1 < _help.Signatures.Count);
    }

    public string CommandName => _help.CommandName;
    public bool IsDotNetMethod => _help.IsDotNetMethod;
    public bool IsMethodSignature => _help.IsMethodSignature;

    public bool IsRefreshing
    {
        get => _isRefreshing;
        internal set
        {
            if (SetProperty(ref _isRefreshing, value))
            {
                PreviousSetCommand.NotifyCanExecuteChanged();
                NextSetCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string Origin
    {
        get
        {
            if (IsMethodSignature)
            {
                var suffix = _help.Source switch
                {
                    CommandSignatureSource.DebuggerFrame => " | Stopped frame",
                    CommandSignatureSource.DebuggerCaller => " | Caller frame",
                    CommandSignatureSource.LocalModuleDraft => " | Module draft: " + _help.SourceFileName,
                    CommandSignatureSource.LocalModuleDisk => " | Module file: " + _help.SourceFileName,
                    _ => string.Empty
                };
                var kind = IsDotNetMethod ? ".NET" : "PowerShell";
                var prefix = _help.Source == CommandSignatureSource.EditorDraft ? "Editor draft | " : string.Empty;
                return $"{prefix}{kind} method | {_help.ModuleName}{suffix}";
            }
            if (_help.Source == CommandSignatureSource.EditorDraft)
            {
                return "Editor draft";
            }
            if (_help.Source is CommandSignatureSource.DotSourcedDraft or CommandSignatureSource.DotSourcedDisk or
                CommandSignatureSource.LocalScriptDraft or CommandSignatureSource.LocalScriptDisk)
            {
                var badge = _help.Source switch
                {
                    CommandSignatureSource.DotSourcedDisk => "Dot-sourced file",
                    CommandSignatureSource.LocalScriptDraft => "Script draft",
                    CommandSignatureSource.LocalScriptDisk => "Script file",
                    _ => "Dot-sourced draft"
                };
                return _help.SourceFileName is { Length: > 0 } file ? $"{badge} | {file}" : badge;
            }
            if (_help.Source is CommandSignatureSource.LocalModuleDraft or CommandSignatureSource.LocalModuleDisk)
            {
                var badge = _help.Source == CommandSignatureSource.LocalModuleDraft ? "Module draft" : "Module file";
                return string.Join(" | ", new[] { badge, _help.ModuleName, _help.SourceFileName }.Where(label => !string.IsNullOrEmpty(label)));
            }

            var alias = string.IsNullOrWhiteSpace(_help.InvocationName) ||
                string.Equals(_help.InvocationName, CommandName, StringComparison.OrdinalIgnoreCase)
                ? null : $"Invoked as {_help.InvocationName}";
            var source = _help.Source switch
            {
                CommandSignatureSource.DebuggerFrame => "Stopped frame",
                CommandSignatureSource.DebuggerCaller => "Caller frame",
                _ => null
            };
            return string.Join(" | ", new[] { source, _help.ModuleName, alias }.Where(label => !string.IsNullOrEmpty(label)));
        }
    }

    public int SelectedIndex => _selectedIndex;
    public CommandSignatureSet SelectedSignature => _help.Signatures[SelectedIndex];
    public string Syntax => SelectedSignature.Syntax;
    public bool HasMultipleSets => _help.Signatures.Count > 1;
    public string SetCounter => $"{SelectedIndex + 1}/{_help.Signatures.Count}";
    public string SetName => IsMethodSignature ? "Overload" :
        SelectedSignature.Name is "" or "__AllParameterSets" ? "All parameters" : SelectedSignature.Name;
    public string SetLabel => SelectedSignature.IsDefault && HasMultipleSets ? SetName + " (default)" : SetName;

    public CommandSignatureParameter? ActiveParameter => SelectedSignature.Parameters.FirstOrDefault(parameter =>
        string.Equals(parameter.Name, SelectedSignature.ActiveParameter, StringComparison.OrdinalIgnoreCase));

    public bool HasActiveParameter => ActiveParameter is not null;
    public string ActiveParameterLabel => ActiveParameter is { } parameter ? (IsMethodSignature ? "" : "-") + parameter.Name : string.Empty;
    public string ActiveParameterDetails
    {
        get
        {
            if (ActiveParameter is not { } parameter)
            {
                return string.Empty;
            }

            var details = new List<string> { parameter.TypeName, parameter.IsMandatory ? "Required" : "Optional" };
            if (parameter.Position is { } position)
            {
                details.Add((IsMethodSignature ? "Argument " : "Position ") +
                    (IsMethodSignature ? position + 1 : position).ToString(CultureInfo.InvariantCulture));
            }
            if (parameter.TakesPipelineInput)
            {
                details.Add("Accepts pipeline input");
            }

            return string.Join(" | ", details.Where(detail => !string.IsNullOrEmpty(detail)));
        }
    }

    public string KeyboardHint => !HasMultipleSets ? "Esc: close" :
        IsMethodSignature ? "PgUp/PgDn: overloads | Esc: close" : "PgUp/PgDn: sets | Esc: close";
    public string PreviousLabel => IsMethodSignature ? "Previous overload" : "Previous parameter set";
    public string NextLabel => IsMethodSignature ? "Next overload" : "Next parameter set";
    public string SyntaxLabel => IsMethodSignature ? "Method signature" : "Command syntax";
    public IRelayCommand PreviousSetCommand { get; }
    public IRelayCommand NextSetCommand { get; }

    internal CommandSignatureViewModel WithRefreshedHelp(CommandSignatureHelp help)
    {
        var refreshed = new CommandSignatureViewModel(help);
        if (_preferredSetName is not null)
        {
            for (var index = 0; index < help.Signatures.Count; index++)
            {
                if (string.Equals(help.Signatures[index].Name, _preferredSetName, StringComparison.OrdinalIgnoreCase) &&
                    (!help.IsMethodSignature || help.Signatures[index].ActiveParameter is not null ||
                        refreshed.SelectedSignature.ActiveParameter is null))
                {
                    refreshed._selectedIndex = index;
                    refreshed._preferredSetName = _preferredSetName;
                    break;
                }
            }
        }

        return refreshed;
    }

    public void ShiftSelection(int delta)
    {
        if (!SetProperty(ref _selectedIndex, Math.Clamp(_selectedIndex + delta, 0, _help.Signatures.Count - 1),
                nameof(SelectedIndex)))
        {
            return;
        }

        _preferredSetName = SelectedSignature.Name;
        OnPropertyChanged(nameof(SelectedSignature));
        OnPropertyChanged(nameof(Syntax));
        OnPropertyChanged(nameof(SetCounter));
        OnPropertyChanged(nameof(SetName));
        OnPropertyChanged(nameof(SetLabel));
        OnPropertyChanged(nameof(ActiveParameter));
        OnPropertyChanged(nameof(HasActiveParameter));
        OnPropertyChanged(nameof(ActiveParameterLabel));
        OnPropertyChanged(nameof(ActiveParameterDetails));
        PreviousSetCommand.NotifyCanExecuteChanged();
        NextSetCommand.NotifyCanExecuteChanged();
    }
}
