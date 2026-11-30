using System.Management.Automation;
using System.Management.Automation.Host;
using System.Security;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private PSCredential ReadHostCredential(string caption, string message, string? userName, string? targetName,
        PSCredentialTypes allowedCredentialTypes, PSCredentialUIOptions options)
    {
        var allowsGeneric = (allowedCredentialTypes & PSCredentialTypes.Generic) != 0;
        var allowsDomain = (allowedCredentialTypes & PSCredentialTypes.Domain) != 0;
        if (!allowsGeneric && !allowsDomain)
        {
            throw new HostException("This credential prompt does not allow a supported credential type.");
        }

        // ReadOnlyUserName combines the AlwaysPrompt and ValidateUserNameSyntax bits in PowerShell 7.7.
        var readOnly = (options & PSCredentialUIOptions.ReadOnlyUserName) == PSCredentialUIOptions.ReadOnlyUserName;
        var validateSyntax = (options & PSCredentialUIOptions.ValidateUserNameSyntax) != 0;
        var initialUserName = userName ?? string.Empty;
        if (!IsUsableCredentialUserName(initialUserName))
        {
            initialUserName = string.Empty;
        }
        if (readOnly && (initialUserName.Length == 0 || (validateSyntax && !HasCredentialUserNameSyntax(initialUserName))))
        {
            throw new HostException("This credential prompt requires a valid read-only username.");
        }

        // Target and type flags describe the request; PSCredential does not carry a type or require a target prefix.
        var fields = new HostPromptCredential(initialUserName,
            LimitHostText(targetName, 256), readOnly, validateSyntax, allowsGeneric, allowsDomain);
        var reply = (HostPromptResponse.Credential)WaitForHostReply(HostPromptKind.Credential,
            string.IsNullOrWhiteSpace(caption) ? "PowerShell credential" : caption, message, credential: fields);

        try
        {
            // The SDK stores the SecureString by reference. Only a failed handoff disposes it here.
            return new PSCredential(reply.UserName, reply.Password);
        }
        catch
        {
            reply.Password.Dispose();
            throw;
        }
    }

    private static bool TryAcceptHostCredential(HostInteraction owner, PendingHostPrompt pending, HostPromptResponse.Credential response)
    {
        if (pending.Request.Credential is not { } fields || response.Password is not { } password ||
            !IsUsableCredentialUserName(response.UserName) ||
            (fields.IsUserNameReadOnly && !string.Equals(fields.UserName, response.UserName, StringComparison.Ordinal)) ||
            (fields.ValidateUserNameSyntax && !HasCredentialUserNameSyntax(response.UserName)))
        {
            return false;
        }

        SecureString? copy = null;
        try
        {
            if (password.Length > HostPromptRequest.MaximumInputLength)
            {
                return false;
            }

            copy = password.Copy();
            // A mutable caller-owned password can change between the length check and copying.
            if (copy.Length > HostPromptRequest.MaximumInputLength || owner.Cancellation.IsCancellationRequested)
            {
                return false;
            }

            copy.MakeReadOnly();
            if (!pending.Reply.TrySetResult(new HostPromptResponse.Credential(response.UserName, copy)))
            {
                return false;
            }

            copy = null; // Ownership transferred to the waiting worker.
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
        finally
        {
            copy?.Dispose();
        }
    }

    private static bool IsUsableCredentialUserName(string? userName) =>
        userName is { Length: > 0 and <= HostPromptRequest.MaximumUserNameLength } &&
        !string.IsNullOrWhiteSpace(userName) && !userName.Any(char.IsControl);

    // Check the shape of a bare name, DOMAIN\user, or user@domain, not account or DNS rules.
    // Delimiters must be unique and each component must be nonempty without edge whitespace.
    private static bool HasCredentialUserNameSyntax(string userName)
    {
        var name = userName.AsSpan();
        var separator = name.IndexOfAny('\\', '@');
        if (separator < 0)
        {
            return IsCredentialNamePart(name);
        }

        var suffix = name[(separator + 1)..];
        return IsCredentialNamePart(name[..separator]) && IsCredentialNamePart(suffix) && !suffix.ContainsAny('\\', '@');
    }

    private static bool IsCredentialNamePart(ReadOnlySpan<char> part) =>
        !part.IsEmpty && !char.IsWhiteSpace(part[0]) && !char.IsWhiteSpace(part[^1]);
}
