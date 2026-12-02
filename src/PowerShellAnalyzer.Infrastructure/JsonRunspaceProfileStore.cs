using System.Text.Json;
using System.Text.Json.Serialization;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

public sealed class JsonRunspaceProfileStore : IRunspaceProfileStore
{
    private const int ByteLimit = 208 * 1024;
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true, MaxDepth = 4, WriteIndented = true
    };

    public Task<RunspaceStartupProfile> LoadAsync(string profileRoot, CancellationToken cancellationToken = default) =>
        Task.Run(() => LoadCoreAsync(GetPath(profileRoot), cancellationToken), cancellationToken);

    public Task SaveAsync(string profileRoot, RunspaceStartupProfile edited, CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            Validate(edited);
            var path = GetPath(profileRoot);
            var directory = Path.GetDirectoryName(path)!;
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
            else Directory.CreateDirectory(directory, PrivateFile | UnixFileMode.UserExecute);

            await using var writer = new FileStream(Path.Combine(directory, "startup-profile.lock"), OpenOptions(FileMode.OpenOrCreate));
            if ((await LoadCoreAsync(path, cancellationToken).ConfigureAwait(false)).Revision != edited.Revision)
                throw new InvalidOperationException("The profile changed in another window. Reopen it before saving.");

            var temporary = Path.Combine(directory, $".startup-profile-{Guid.NewGuid():N}.tmp");
            var ownsFile = false;
            try
            {
                await using (var stream = new FileStream(temporary, OpenOptions(FileMode.CreateNew)))
                {
                    ownsFile = true;
                    var record = new StoredProfile(1, edited with { Revision = Guid.NewGuid() });
                    await JsonSerializer.SerializeAsync(stream, record, Options, cancellationToken).ConfigureAwait(false);
                    if (stream.Length > ByteLimit) throw new InvalidDataException("The profile is too large.");
                    await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporary, path, overwrite: true);
                ownsFile = false;
            }
            finally
            {
                if (ownsFile)
                {
                    try { File.Delete(temporary); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }
        }, cancellationToken);

    private static async Task<RunspaceStartupProfile> LoadCoreAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            await using var stream = OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()
                ? UnixWorkspaceRead.OpenOrdinaryDocument(path)
                : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var length = stream.Length;
            if (length is <= 0 or > ByteLimit) throw new InvalidDataException("Invalid startup profile size.");
            var buffer = new byte[(int)length + 1];
            var count = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, token).ConfigureAwait(false);
            if (count != length) throw new IOException("The startup profile changed while it was being read.");
            if (JsonSerializer.Deserialize<StoredProfile>(buffer.AsSpan(0, count), Options) is not
                { Version: 1, Profile: { } profile } || profile.Revision == Guid.Empty)
                throw new InvalidDataException("Unknown startup profile format.");

            Validate(profile);
            return profile;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return RunspaceStartupProfile.Default; }
        catch (JsonException error) { throw new InvalidDataException("The startup profile is not valid JSON.", error); }
    }

    private static void Validate(RunspaceStartupProfile profile)
    {
        if (profile.ScriptText is not { Length: <= RunspaceStartupProfile.MaximumScriptLength } || profile.ScriptText.Contains('\0'))
            throw new InvalidDataException("Use at most 32,768 characters and no null characters in the runspace profile.");
        if (profile.Enabled && string.IsNullOrWhiteSpace(profile.ScriptText))
            throw new InvalidDataException("Enter PowerShell source before enabling the profile.");
    }

    private static FileStreamOptions OpenOptions(FileMode mode)
    {
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.Asynchronous };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = PrivateFile;
        return options;
    }

    private static string GetPath(string profileRoot) => Path.Combine(Path.GetFullPath(profileRoot), "Runspaces", "startup-profile.json");
    private sealed record StoredProfile(int Version, RunspaceStartupProfile Profile);
}
