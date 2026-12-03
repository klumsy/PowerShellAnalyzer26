using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public async Task<IReadOnlyList<HelpTopic>> ListHelpTopicsAsync(CancellationToken cancellationToken = default)
    {
        const string discover = """
            $ExecutionContext.SessionState.Provider.GetAll()
            Microsoft.PowerShell.Core\Get-Command -Name '*' -All -CommandType Alias,Cmdlet,Function,Filter -TotalCount 2048
            Microsoft.PowerShell.Core\Get-Help -Name 'about_*' -Category HelpFile -ErrorAction Ignore
            """;
        var rows = await InvokeObjectsAsync(discover, cancellationToken, TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);
        var topics = new Dictionary<string, HelpTopic>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows.Take(4096))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (row.BaseObject is ProviderInfo provider &&
                PowerShellProviderTopics.CreateQuery(provider.Name, provider.ModuleName) is { } providerQuery)
            {
                topics.TryAdd(providerQuery, new(provider.Name, "Provider",
                    string.IsNullOrEmpty(provider.ModuleName) ? "Runspace" : provider.ModuleName, providerQuery));
            }
            else if (row.BaseObject is CommandInfo command)
            {
                var module = command.ModuleName;
                var lookupName = string.IsNullOrEmpty(module) ? command.Name : $"{module}\\{command.Name}";
                var source = command is AliasInfo { Definition.Length: > 0 } alias ? alias.Definition :
                    string.IsNullOrEmpty(module) ? "Runspace" : module;
                topics.TryAdd(lookupName, new(command.Name, command.CommandType.ToString(), source, lookupName));
            }
            else if (row.Properties["Name"]?.Value is string name && PowerShellConceptTopics.GetReferenceUri(name) is not null)
            {
                topics.TryAdd(name, new(name, "Concept", "Local help", name));
            }
        }
        foreach (var topic in PowerShellConceptTopics.Suggested)
            topics.TryAdd(topic.LookupName, topic);
        return topics.Values.OrderBy(static topic => topic.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static topic => topic.Source, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
