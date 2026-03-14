using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public sealed class SessionProjectionService : ISessionProjectionService
{
    public SessionProjection Create() => new();
}
