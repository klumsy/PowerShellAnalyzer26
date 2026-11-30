using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class CommandSignatureViewModel : ViewModelBase
{
    private readonly CommandSignatureHelp _help;
    private int _selectedIndex;

    public CommandSignatureViewModel(CommandSignatureHelp help)
    {
        ArgumentException.ThrowIfNullOrEmpty(help.CommandName);
        if (help.Signatures.Count == 0)
        {
            throw new ArgumentException("At least one parameter set is required.", nameof(help));
        }

        _help = help;
        _selectedIndex = Math.Clamp(help.SelectedIndex, 0, help.Signatures.Count - 1);
        PreviousSetCommand = new RelayCommand(() => ShiftSelection(-1), () => SelectedIndex > 0);
        NextSetCommand = new RelayCommand(() => ShiftSelection(1), () => SelectedIndex + 1 < _help.Signatures.Count);
    }

    public string CommandName => _help.CommandName;

    public string Origin
    {
        get
        {
            if (_help.Source == CommandSignatureSource.EditorDraft)
            {
                return "Editor draft";
            }
            if (_help.Source is CommandSignatureSource.DotSourcedDraft or CommandSignatureSource.DotSourcedDisk)
            {
                var badge = _help.Source == CommandSignatureSource.DotSourcedDisk ? "Dot-sourced file" : "Dot-sourced draft";
                return _help.SourceFileName is { Length: > 0 } file ? $"{badge} | {file}" : badge;
            }

            var alias = string.IsNullOrWhiteSpace(_help.InvocationName) ||
                string.Equals(_help.InvocationName, CommandName, StringComparison.OrdinalIgnoreCase)
                ? null : $"Invoked as {_help.InvocationName}";
            var source = _help.Source == CommandSignatureSource.DebuggerFrame ? "Stopped frame" : null;
            return string.Join(" | ", new[] { source, _help.ModuleName, alias }.Where(label => !string.IsNullOrEmpty(label)));
        }
    }

    public int SelectedIndex => _selectedIndex;
    public CommandSignatureSet SelectedSignature => _help.Signatures[SelectedIndex];
    public string Syntax => SelectedSignature.Syntax;
    public bool HasMultipleSets => _help.Signatures.Count > 1;
    public string SetCounter => $"{SelectedIndex + 1}/{_help.Signatures.Count}";
    public string SetName => SelectedSignature.Name is "" or "__AllParameterSets" ? "All parameters" : SelectedSignature.Name;
    public string SetLabel => SelectedSignature.IsDefault && HasMultipleSets ? SetName + " (default)" : SetName;

    public CommandSignatureParameter? ActiveParameter => SelectedSignature.Parameters.FirstOrDefault(parameter =>
        string.Equals(parameter.Name, SelectedSignature.ActiveParameter, StringComparison.OrdinalIgnoreCase));

    public bool HasActiveParameter => ActiveParameter is not null;
    public string ActiveParameterLabel => ActiveParameter is { } parameter ? "-" + parameter.Name : string.Empty;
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
                details.Add("Position " + position.ToString(CultureInfo.InvariantCulture));
            }
            if (parameter.TakesPipelineInput)
            {
                details.Add("Accepts pipeline input");
            }

            return string.Join(" | ", details.Where(detail => !string.IsNullOrEmpty(detail)));
        }
    }

    public string KeyboardHint => HasMultipleSets ? "PgUp/PgDn: sets | Esc: close" : "Esc: close";
    public IRelayCommand PreviousSetCommand { get; }
    public IRelayCommand NextSetCommand { get; }

    public void ShiftSelection(int delta)
    {
        if (!SetProperty(ref _selectedIndex, Math.Clamp(_selectedIndex + delta, 0, _help.Signatures.Count - 1),
                nameof(SelectedIndex)))
        {
            return;
        }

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
