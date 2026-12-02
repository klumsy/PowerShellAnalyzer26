using System.Collections;
using System.Management.Automation;
using System.Text.Json;
using Microsoft.PowerShell.Commands;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private static void AddLaunchArguments(System.Management.Automation.PowerShell pipeline, ScriptLaunchOptions launch)
    {
        var named = new Hashtable(StringComparer.OrdinalIgnoreCase);
        foreach (var argument in launch.NamedArguments.EnumerateObject())
            named.Add(argument.Name, GetLaunchValue(argument.Value));
        pipeline.AddArgument(named).AddArgument(launch.PositionalArguments.EnumerateArray().Select(GetLaunchValue).ToArray());
    }

    private static object? GetLaunchValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number when value.TryGetInt32(out var integer) => integer,
        JsonValueKind.Number when value.TryGetInt64(out var integer) => integer,
        JsonValueKind.Number => value.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Array => value.EnumerateArray().Select(GetLaunchValue).ToArray(),
        _ => null
    };

    private LaunchLocation CaptureLaunchLocation()
    {
        var path = _runspace.SessionStateProxy.Path;
        return new(path.CurrentLocation.Path, path.CurrentFileSystemLocation.Path);
    }

    private void SetLaunchLocation(string path)
    {
        using var location = BuildLiteralLocationPipeline(path);
        location.Invoke();
    }

    private System.Management.Automation.PowerShell BuildLiteralLocationPipeline(string path)
    {
        var location = System.Management.Automation.PowerShell.Create();
        location.Runspace = _runspace;
        location.AddCommand(new CmdletInfo("Set-Location", typeof(SetLocationCommand)))
            .AddParameter("LiteralPath", path)
            .AddParameter("ErrorAction", ActionPreference.Stop);
        return location;
    }

    private sealed record LaunchLocation(string Current, string FileSystem);
}
