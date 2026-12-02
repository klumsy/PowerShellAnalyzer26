using System.Management.Automation;
using Microsoft.PowerShell.Commands;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public Task<ProviderPathResolution> TryResolveProviderPathAsync(ProviderLocationContext context, string literalPath,
        CancellationToken cancellationToken = default) => string.IsNullOrWhiteSpace(literalPath) || literalPath.Length > 32768 || literalPath.Contains('\0')
        ? Task.FromResult(new ProviderPathResolution(null, "Enter one literal provider path."))
        : RunIdleProviderQueryAsync(context, ProviderPathResolution.Unavailable, () => ResolveProviderPath(literalPath),
            error => new(null, error.ErrorRecord?.ToString() ?? error.Message), cancellationToken);

    private ProviderPathResolution ResolveProviderPath(string literalPath)
    {
        var queryPath = literalPath == "." ? _runspace.SessionStateProxy.Path.CurrentLocation.Path : literalPath;
        using var query = System.Management.Automation.PowerShell.Create();
        query.Runspace = _runspace;
        query.AddCommand(new CmdletInfo("Get-Item", typeof(GetItemCommand)))
            .AddParameter("LiteralPath", new[] { queryPath }).AddParameter("Force").AddParameter("ErrorAction", ActionPreference.Stop);
        var records = RunWithoutBreakpoints(() => query.Invoke());
        if (records.Count != 1 || records[0] is not { } item || ReadNote(item, "PSPath") is not string { Length: > 0 } path ||
            ReadNote(item, "PSProvider") is not ProviderInfo provider || ReadNote(item, "PSIsContainer") is not bool container)
            return new(null, "PowerShell did not resolve one item at that path.");

        if (path.IndexOf("::", StringComparison.Ordinal) is not (>= 1 and var separator))
            return new(null, "The provider did not return an exact path.");
        var drive = ReadNote(item, "PSDrive") as PSDriveInfo;
        var qualifier = path[..(separator + 2)];
        var nativePath = path[(separator + 2)..];
        var file = provider.ImplementingType == typeof(FileSystemProvider) && item.BaseObject is FileInfo or DirectoryInfo
            ? (FileSystemInfo)item.BaseObject : null;
        var filePath = file is null ? null : Path.TrimEndingDirectorySeparator(file.FullName);
        var literal = filePath is null ? path : qualifier + filePath;
        var location = QualifyDrive(drive, filePath ?? nativePath, filePath is not null) ?? literal;
        var parent = ResolveProviderParent(drive, provider, qualifier, nativePath, location, filePath);
        var name = file?.Name ?? ReadNote(item, "PSChildName") as string;
        name = string.IsNullOrEmpty(name) ? nativePath.Length == 0 ? drive?.Name ?? provider.Name : nativePath : name;
        long? size = file is FileInfo info ? info.Length : null;
        var modified = file?.LastWriteTimeUtc;
        // Capture metadata only. A variable, environment item or function may contain sensitive values or executable text.
        var metadata = new PSObject();
        metadata.Properties.Add(new PSNoteProperty("PSPath", literal));
        if (size is not null) metadata.Properties.Add(new PSNoteProperty("SizeBytes", size));
        if (modified is not null) metadata.Properties.Add(new PSNoteProperty("LastModifiedUtc", modified));
        return new(new(name, filePath ?? location, container, provider.Name, drive?.Root, null, metadata)
        {
            LiteralProviderPath = literal,
            LocationPath = location,
            ParentLocationPath = parent,
            SizeBytes = size,
            LastModifiedUtc = modified
        }, null);
    }

    private string? ResolveProviderParent(PSDriveInfo? drive, ProviderInfo provider, string qualifier, string nativePath,
        string location, string? filePath)
    {
        if (filePath is not null)
        {
            if (Path.GetDirectoryName(filePath) is not { } parent) return null;
            // A mounted drive's root is the end of this route, even if it has a physical parent.
            return drive is { Name: not "/" } && location.StartsWith(drive.Name + ":", StringComparison.OrdinalIgnoreCase)
                ? QualifyDrive(drive, parent, fileSystem: true) : qualifier + parent;
        }

        if (nativePath.Length == 0 || drive is { Root.Length: > 0 } &&
            string.Equals(drive.Root.TrimEnd('/', '\\'), nativePath.TrimEnd('/', '\\'), StringComparison.OrdinalIgnoreCase)) return null;
        if (provider.ImplementingType.Assembly == typeof(FileSystemProvider).Assembly &&
            provider.Name is "Environment" or "Alias" or "Variable" or "Function")
            return drive is null ? qualifier : drive.Name + ":";

        try
        {
            var parent = _runspace.SessionStateProxy.Path.ParseParent(location, string.Empty);
            return string.IsNullOrWhiteSpace(parent) || parent == location ? null : parent;
        }
        catch (Exception error) when (error is RuntimeException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static object? ReadNote(PSObject item, string property) => item.Properties[property] is PSNoteProperty note
        ? note.Value is PSObject wrapper ? wrapper.BaseObject : note.Value : null;

    private static string? QualifyDrive(PSDriveInfo? drive, string path, bool fileSystem)
    {
        if (drive is not { Name: { Length: > 0 } name } || name == "/") return null;
        if (fileSystem && Path.IsPathFullyQualified(drive.Root) && Path.IsPathFullyQualified(path))
        {
            var relative = Path.GetRelativePath(drive.Root, path);
            if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                return null;
            return name + ":" + Path.DirectorySeparatorChar + (relative == "." ? string.Empty : relative);
        }
        if (drive.Root.Length == 0) return name + ":" + path.TrimStart('/', '\\');
        // Preserve named provider roots only when the returned native path belongs to that drive.
        var root = drive.Root.TrimEnd('/', '\\');
        if (path.Equals(root, StringComparison.OrdinalIgnoreCase)) return name + ":\\";
        return path.Length > root.Length && path[root.Length] is '/' or '\\' && path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            ? name + ":" + path[root.Length..] : null;
    }
}
