namespace PowerShellAnalyzer.Application.Abstractions;

public interface IObjectDisplayTextService
{
    string DescribeIdentity(object? value);
}
