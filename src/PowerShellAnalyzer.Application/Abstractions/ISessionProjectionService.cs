using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface ISessionProjectionService
{
    SessionProjection Create();
}
