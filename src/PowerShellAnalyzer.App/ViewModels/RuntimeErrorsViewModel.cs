using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class RuntimeErrorsViewModel : ViewModelBase
{
    private ErrorRow? _selectedError;
    private bool _isNavigating;
    private string _status = string.Empty;

    internal RuntimeErrorsViewModel(IEnumerable<RuntimeErrorSnapshot> errors,
        Func<RuntimeErrorSource, Func<bool>, CancellationToken, Task<WorkspaceSymbolNavigation?>>? navigate)
    {
        Navigate = navigate;
        Errors = errors.Take(RuntimeErrorSnapshot.CaptureLimit).Select((error, index) => new ErrorRow(index + 1, error)).ToArray();
        _selectedError = Errors.FirstOrDefault();
    }

    internal Func<RuntimeErrorSource, Func<bool>, CancellationToken, Task<WorkspaceSymbolNavigation?>>? Navigate { get; }
    public IReadOnlyList<ErrorRow> Errors { get; }
    public bool HasNavigator => Navigate is not null;
    public ErrorRow? SelectedError
    {
        get => _selectedError;
        set
        {
            if (!SetProperty(ref _selectedError, value)) return;
            Status = string.Empty;
            OnPropertyChanged(nameof(CanGoToSource));
        }
    }
    public string Status { get => _status; internal set => SetProperty(ref _status, value); }
    public bool IsNavigating
    {
        get => _isNavigating;
        internal set
        {
            if (SetProperty(ref _isNavigating, value)) OnPropertyChanged(nameof(CanGoToSource));
        }
    }
    public bool CanGoToSource => !IsNavigating && Navigate is not null &&
        SelectedError?.Error.Source is { FilePath: not null, SourceFingerprint: not null };

    public sealed class ErrorRow
    {
        internal ErrorRow(int number, RuntimeErrorSnapshot error)
        {
            Number = number;
            Error = error;
            SourcePreview = error.Source is { } source ? OwnedSourceExcerpt.FromRuntimeError(source) : null;
        }

        public int Number { get; }
        public RuntimeErrorSnapshot Error { get; }
        public string Label => $"{Number:00}  {Error.Category}";
        public string Location => Error.Source is { } source
            ? $"{(source.FilePath is { } path ? Path.GetFileName(path) : "Script")}:{source.Line}:{source.Column}"
            : "No verified location";
        public string FullLocation => Error.Source is { FilePath: { } path } source ? $"{path}:{source.Line}:{source.Column}" : Location;
        public string Identifier => string.IsNullOrWhiteSpace(Error.ErrorId) ? "(no error ID)" : Error.ErrorId;
        public OwnedSourceExcerpt? SourcePreview { get; }
        public bool HasSource => SourcePreview is not null;
        public bool HasStack => !string.IsNullOrWhiteSpace(Error.ScriptStack);
        internal string CopyText => string.Join(Environment.NewLine,
            new[] { Error.Message, $"Error ID: {Identifier}", $"Category: {Error.Category}", $"Exception: {Error.ExceptionType}",
                $"Location: {FullLocation}", Error.Invocation.Length > 0 ? $"Invocation: {Error.Invocation}" : string.Empty,
                Error.Source?.CapturedLine ?? string.Empty, HasStack ? "PowerShell stack:" : string.Empty, Error.ScriptStack }
                .Where(line => line.Length > 0));
    }
}
