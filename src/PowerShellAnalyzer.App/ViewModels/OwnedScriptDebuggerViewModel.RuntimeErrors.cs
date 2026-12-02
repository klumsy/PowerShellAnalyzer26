using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class OwnedScriptDebuggerViewModel
{
    private readonly List<RuntimeErrorSnapshot> _runtimeErrors = [];

    public bool HasRuntimeErrors => _runtimeErrors.Count > 0;
    public string RuntimeErrorsLabel => $"Errors {_runtimeErrors.Count}";
    internal RuntimeErrorSnapshot[] CaptureRuntimeErrors() => _runtimeErrors.ToArray();
}
