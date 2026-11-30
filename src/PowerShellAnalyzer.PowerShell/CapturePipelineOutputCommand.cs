using System.Management.Automation;

namespace PowerShellAnalyzer.PowerShell;

[Cmdlet(VerbsData.Publish, "PSAResult")]
internal sealed class CapturePipelineOutputCommand : Cmdlet
{
    internal static CmdletInfo CommandInfo { get; } = new("Publish-PSAResult", typeof(CapturePipelineOutputCommand));

    [Parameter(Mandatory = true)]
    public Action<PSObject?> Capture { get; set; } = null!;

    [Parameter(ValueFromPipeline = true)]
    public PSObject? InputObject { get; set; }

    protected override void ProcessRecord()
    {
        Capture(InputObject);
        WriteObject(InputObject, enumerateCollection: false);
    }
}
