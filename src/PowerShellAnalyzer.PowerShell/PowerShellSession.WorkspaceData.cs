namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private bool CanUseWorkspaceDataPath(SourceOutputCompletion.WorkspaceDataPath path)
    {
        if (path.PathVariable is { } variable && HasLiveDraftVariable(variable) ||
            ReadRequirementDirectory() is not { } current ||
            path.RequiredDirectory is { } required && !string.Equals(current, required,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return false;
        if (!OperatingSystem.IsWindows()) return true;

        // Do not mistake an absolute PSDrive path for a physical drive path.
        var volume = Path.GetPathRoot(path.FullPath);
        if (volume is not { Length: 3 } || volume[1] != ':') return false;
        try
        {
            var drive = _runspace.SessionStateProxy.Drive.Get(volume[..1]);
            return drive?.Provider.ImplementingType == typeof(Microsoft.PowerShell.Commands.FileSystemProvider) &&
                string.Equals(Path.TrimEndingDirectorySeparator(drive.Root), Path.TrimEndingDirectorySeparator(volume),
                    StringComparison.OrdinalIgnoreCase);
        }
        catch (System.Management.Automation.DriveNotFoundException)
        {
            return false;
        }
    }
}
