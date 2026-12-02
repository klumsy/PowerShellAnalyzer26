using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IScriptLaunchProfileStore
{
    Task<ScriptLaunchProfileSet> LoadAsync(string profileRoot, string scriptPath, CancellationToken token = default);

    Task<ScriptLaunchProfileSet> SaveAsync(string profileRoot, string scriptPath, ScriptLaunchProfileSet edited,
        CancellationToken token = default);
}
