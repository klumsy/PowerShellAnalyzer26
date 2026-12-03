using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private async Task<HelpContent> ReadProviderHelpAsync(string query, CancellationToken token)
    {
        if (PowerShellProviderTopics.ReadLookup(query) is not { } lookup)
            throw new InvalidOperationException("Enter an exact provider name or choose a provider from Topics.");

        // Use registered metadata, not a provider path. No drives or item values are opened.
        const string script = """
            param([string]$lookup)
            $parts = $lookup.Split('\')
            $matches = @($ExecutionContext.SessionState.Provider.GetAll().Where({
                $_.Name -ieq $parts[-1] -and ($parts.Count -eq 1 -or $_.ModuleName -ieq $parts[0])
            }))
            if ($matches.Count -ne 1) {
                [pscustomobject]@{ Count = $matches.Count }
                return
            }
            $provider = $matches[0]
            $qualified = if ($provider.ModuleName) { "$($provider.ModuleName)\$($provider.Name)" } else { $provider.Name }
            $article = $null
            try {
                $help = @(Microsoft.PowerShell.Core\Get-Help -Name $qualified -Category Provider -Full -ErrorAction Stop)
                if ($help.Count -eq 1 -and $help[0].PSTypeNames -contains 'ProviderHelpInfo' -and
                    $help[0].Name -ieq $provider.Name) { $article = $help[0] }
            } catch { }
            $provider
            [pscustomobject]@{
                DriveNames = @(foreach ($drive in $provider.Drives) { $drive.Name + ':' })
                Article = $article
                RawText = if ($article) { $article | Microsoft.PowerShell.Utility\Out-String -Width 120 } else { '' }
            }
            """;
        var rows = await InvokeObjectsAsync(script, token, TimeSpan.FromMilliseconds(250), lookup).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (rows is not [{ BaseObject: ProviderInfo provider }, var row])
            throw new InvalidOperationException(rows is [var candidate] && candidate.Properties["Count"]?.Value is int count && count > 1
                ? "More than one registered provider has that name. Choose its module-qualified entry from Topics."
                : "That provider is not registered in the current runspace.");

        var drives = ProviderHelpStrings(row.Properties["DriveNames"]?.Value);
        var native = row.Properties["Article"]?.Value as PSObject;
        var raw = (row.Properties["RawText"]?.Value as string)?.Trim() ?? string.Empty;
        var synopsis = ProviderHelpStrings(native?.Properties["Synopsis"]?.Value).FirstOrDefault() ??
            (native is null ? "No local provider article is installed. The details below come from this runspace." : string.Empty);
        var description = ProviderHelpStrings(native?.Properties["DetailedDescription"]?.Value);
        var reference = PowerShellProviderTopics.Reference(provider.Name, provider.ModuleName);
        return new HelpContent(query, provider.Name, provider.Name, provider.ModuleName, "Provider", null,
            synopsis, [], description, [], [], [], [], [], [new("about_Providers", null)], reference?.Uri, raw,
            IsPartialLocalHelp: native is null && reference is not null)
        {
            ConceptSections = [new("In this runspace", [
                new(drives.Length == 0 ? "Drives: none mounted" : $"Drives: {string.Join(", ", drives)}", false),
                new($"Capabilities: {provider.Capabilities}", false)
            ])]
        };
    }

    private static string[] ProviderHelpStrings(object? value)
    {
        var items = value is System.Collections.IList list ? list.Cast<object?>() : [value];
        return items.Take(128).Select(item => item switch
        {
            string text => text,
            PSObject wrapped when wrapped.BaseObject is string text => text,
            PSObject wrapped when wrapped.Properties["Text"]?.Value is string text => text,
            _ => string.Empty
        }).Where(text => !string.IsNullOrWhiteSpace(text)).Select(text => text[..Math.Min(text.Length, 16000)].Trim()).ToArray();
    }
}
