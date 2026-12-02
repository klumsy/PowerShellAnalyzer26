using System.Collections;
using System.Management.Automation;
using System.Management.Automation.Runspaces;

namespace PowerShellAnalyzer.PowerShell;

public static class BundledRuntimeProbe
{
    public static string Run()
    {
        using var runspace = RunspaceFactory.CreateRunspace(InitialSessionState.CreateDefault2());
        runspace.Open();
        runspace.SessionStateProxy.SetVariable("PSModuleAutoLoadingPreference", "None");

        // Import only the manifests in the package, not copies found in a user's PSModulePath.
        foreach (var name in new[] { "Microsoft.PowerShell.Management", "Microsoft.PowerShell.Utility" })
        {
            var manifest = Path.Combine(AppContext.BaseDirectory, "Modules", name, name + ".psd1");
            using var import = System.Management.Automation.PowerShell.Create();
            import.Runspace = runspace;
            import.AddCommand("Import-Module").AddParameter("Name", manifest).AddParameter("ErrorAction", ActionPreference.Stop);
            import.Invoke();
        }

        using var pipeline = System.Management.Automation.PowerShell.Create();
        pipeline.Runspace = runspace;
        var enginePath = typeof(PSObject).Assembly.Location;
        var result = pipeline.AddCommand("Microsoft.PowerShell.Management\\Get-Item")
            .AddParameter("LiteralPath", enginePath)
            .AddCommand("Microsoft.PowerShell.Utility\\Select-Object").AddParameter("ExpandProperty", "Name")
            .Invoke<string>();
        if (pipeline.HadErrors || result.Count != 1 || result[0] != Path.GetFileName(enginePath))
            throw new InvalidOperationException(pipeline.Streams.Error.FirstOrDefault()?.ToString() ?? "The embedded PowerShell test pipeline returned an unexpected result.");

        var versions = (IDictionary)runspace.SessionStateProxy.GetVariable("PSVersionTable");
        return versions["PSVersion"]?.ToString() ?? throw new InvalidOperationException("The embedded engine did not report its version.");
    }
}
