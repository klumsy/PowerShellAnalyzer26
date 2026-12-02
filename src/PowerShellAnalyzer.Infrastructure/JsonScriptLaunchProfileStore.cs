using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

public sealed class JsonScriptLaunchProfileStore : IScriptLaunchProfileStore
{
    private const int ByteLimit = 2 * 1024 * 1024;
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 5,
        WriteIndented = true
    };

    public Task<ScriptLaunchProfileSet> LoadAsync(string profileRoot, string scriptPath, CancellationToken token = default) =>
        Task.Run(() =>
        {
            var (path, key) = Locate(profileRoot, scriptPath);
            return ReadAsync(path, key, token);
        }, token);

    public Task<ScriptLaunchProfileSet> SaveAsync(string profileRoot, string scriptPath, ScriptLaunchProfileSet edited,
        CancellationToken token = default) =>
        Task.Run(async () =>
        {
            var (path, key) = Locate(profileRoot, scriptPath);
            if (edited.Profiles.Count > ScriptLaunchProfileSet.MaximumProfiles)
                throw new InvalidDataException($"Save up to {ScriptLaunchProfileSet.MaximumProfiles} profiles per script.");
            var profiles = edited.Profiles.OrderBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            var revision = Guid.NewGuid();
            var stored = new StoredSet(1, key, revision, profiles.Select(profile => new StoredProfile(profile.Name,
                profile.Options.WorkingDirectory, profile.Options.NamedArguments.GetRawText(),
                profile.Options.PositionalArguments.GetRawText())).ToArray());
            var verified = ReadProfiles(stored);
            var directory = Path.GetDirectoryName(path)!;
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
            else Directory.CreateDirectory(directory, PrivateFile | UnixFileMode.UserExecute);

            await using var writer = new FileStream(path + ".lock", CreateOptions(FileMode.OpenOrCreate));
            if ((await ReadAsync(path, key, token).ConfigureAwait(false)).Revision != edited.Revision)
                throw new InvalidOperationException("Saved profiles changed in another window. Reopen Script Launch to refresh them.");

            var temporary = path + $".{revision:N}.tmp";
            var ownsFile = false;
            try
            {
                await using (var stream = new FileStream(temporary, CreateOptions(FileMode.CreateNew)))
                {
                    ownsFile = true;
                    await JsonSerializer.SerializeAsync(stream, stored, JsonOptions, token).ConfigureAwait(false);
                    if (stream.Length > ByteLimit) throw new InvalidDataException("The saved profiles exceed the storage limit.");
                    await stream.FlushAsync(token).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
                File.Move(temporary, path, overwrite: true);
                ownsFile = false;
                return verified;
            }
            finally
            {
                if (ownsFile)
                {
                    try { File.Delete(temporary); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }
        }, token);

    private static async Task<ScriptLaunchProfileSet> ReadAsync(string path, string key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            await using var stream = OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()
                ? UnixWorkspaceRead.OpenOrdinaryDocument(path)
                : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var length = stream.Length;
            if (length is <= 0 or > ByteLimit) throw new InvalidDataException("Invalid launch profile file size.");
            var buffer = new byte[(int)length + 1];
            var count = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, token).ConfigureAwait(false);
            if (count != length) throw new IOException("The launch profiles changed while being read.");
            if (JsonSerializer.Deserialize<StoredSet>(buffer.AsSpan(0, count), JsonOptions) is not
                { Version: 1, Revision: var revision, ScriptPath: var scriptPath, Profiles: not null } stored ||
                revision == Guid.Empty || scriptPath != key)
                throw new InvalidDataException("The launch profile file has an unsupported format or belongs to a different script.");
            return ReadProfiles(stored);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return ScriptLaunchProfileSet.Empty;
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("The launch profiles are not valid JSON.", error);
        }
    }

    private static ScriptLaunchProfileSet ReadProfiles(StoredSet stored)
    {
        if (stored.Profiles.Length > ScriptLaunchProfileSet.MaximumProfiles)
            throw new InvalidDataException("Too many launch profiles.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var profiles = new List<ScriptLaunchProfile>(stored.Profiles.Length);
        foreach (var row in stored.Profiles)
        {
            if (row is null || !ScriptLaunchProfile.IsValidName(row.Name) || !names.Add(row.Name) ||
                row.Named is null || row.Positional is null ||
                !ScriptLaunchOptions.TryParse(row.Directory, row.Named, row.Positional, out var options, out _))
                throw new InvalidDataException("A launch profile has invalid settings or a duplicate name.");
            profiles.Add(new(row.Name, options));
        }
        return new(stored.Revision, profiles.AsReadOnly());
    }

    private static (string Path, string Key) Locate(string profileRoot, string scriptPath)
    {
        if (!Path.IsPathFullyQualified(scriptPath) || !Path.GetExtension(scriptPath).Equals(".ps1", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Launch profiles require a saved PowerShell script.", nameof(scriptPath));
        var key = Path.GetFullPath(scriptPath);
        if (OperatingSystem.IsWindows()) key = key.ToUpperInvariant();
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return (Path.Combine(Path.GetFullPath(profileRoot), "ScriptLaunchProfiles", fingerprint + ".json"), key);
    }

    private static FileStreamOptions CreateOptions(FileMode mode)
    {
        var options = new FileStreamOptions
        {
            Mode = mode, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.Asynchronous
        };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = PrivateFile;
        return options;
    }

    private sealed record StoredSet(int Version, string ScriptPath, Guid Revision, StoredProfile[] Profiles);
    private sealed record StoredProfile(string Name, string? Directory, string Named, string Positional);
}
