using System.Globalization;
using System.Management.Automation;
using System.Management.Automation.Host;
using System.Security;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private const int MaximumHostFields = 24;

    private Dictionary<string, PSObject> ReadStructuredHostFields(string caption, string message,
        IReadOnlyList<FieldDescription> fields)
    {
        if (fields.Count > MaximumHostFields)
        {
            throw new HostException($"The host supports at most {MaximumHostFields} input fields.");
        }

        var result = new Dictionary<string, PSObject>(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var descriptors = new HostPromptField[fields.Count];
        var defaults = new object?[fields.Count];
        var collectionTypes = new Type?[fields.Count];
        for (var index = 0; index < fields.Count; index++)
        {
            var field = fields[index];
            if (field is null || field.Name.Length > 256 || string.IsNullOrWhiteSpace(field.Name) ||
                field.Name.Any(char.IsControl) || !names.Add(field.Name))
            {
                throw new HostException("The host received an invalid or duplicate input field name.");
            }

            // Resolve only known types; a field description cannot request arbitrary CLR type loading.
            (HostPromptFieldKind kind, Type? collectionType) = field.ParameterTypeFullName switch
            {
                "System.String" => (HostPromptFieldKind.Text, null),
                "System.Int32" => (HostPromptFieldKind.Int32, null),
                "System.Boolean" => (HostPromptFieldKind.Boolean, null),
                "System.Security.SecureString" => (HostPromptFieldKind.SecureText, null),
                "System.Management.Automation.PSCredential" => (HostPromptFieldKind.Credential, null),
                "System.String[]" => (HostPromptFieldKind.Text, typeof(string[])),
                "System.Object[]" => (HostPromptFieldKind.Text, typeof(object[])),
                "System.Int32[]" => (HostPromptFieldKind.Int32, typeof(int[])),
                "System.Boolean[]" => (HostPromptFieldKind.Boolean, typeof(bool[])),
                "System.Security.SecureString[]" => (HostPromptFieldKind.SecureText, typeof(SecureString[])),
                "System.Management.Automation.PSCredential[]" => (HostPromptFieldKind.Credential, typeof(PSCredential[])),
                _ => throw new HostException($"The host does not support the type of input field '{field.Name}'.")
            };
            var defaultValue = field.DefaultValue?.BaseObject;
            if (field.DefaultValue is not null && !IsSupportedHostFieldDefault(kind, defaultValue, collectionType))
            {
                throw new HostException($"Input field '{field.Name}' has an unsupported default value.");
            }
            defaults[index] = defaultValue;
            collectionTypes[index] = collectionType;

            var label = field.Label.Replace("&&", "\0", StringComparison.Ordinal)
                .Replace("&", "", StringComparison.Ordinal).Replace('\0', '&');
            descriptors[index] = new HostPromptField(field.Name,
                string.IsNullOrWhiteSpace(label) ? field.Name : LimitHostText(label, 256),
                LimitHostText(field.HelpMessage, 512), kind, field.DefaultValue is not null, field.IsMandatory)
                { IsCollection = collectionType is not null };
        }

        if (descriptors.Length == 0)
        {
            return result;
        }

        var reply = (HostPromptResponse.Fields)WaitForHostReply(HostPromptKind.Structured,
            string.IsNullOrWhiteSpace(caption) ? "PowerShell input" : caption, message, fields: Array.AsReadOnly(descriptors));
        var selectedSecrets = new List<SecureString>();
        try
        {
            for (var index = 0; index < descriptors.Length; index++)
            {
                var field = descriptors[index];
                var answer = reply.Values[index];
                if (answer is HostPromptFieldValue.Omit)
                {
                    continue;
                }

                object value = answer switch
                {
                    HostPromptFieldValue.Default => ReadHostFieldDefault(defaults[index]!, selectedSecrets),
                    HostPromptFieldValue.Items items => ReadHostFieldItems(collectionTypes[index]!, field.Kind, items.Values),
                    _ => ReadHostFieldValue(field.Kind, answer)
                };
                result.Add(field.Name, PSObject.AsPSObject(value));
            }
            return result;
        }
        catch
        {
            DisposeHostFieldSecrets(reply.Values);
            foreach (var secret in selectedSecrets)
            {
                secret.Dispose();
            }
            throw;
        }
    }

    private static object ReadHostFieldValue(HostPromptFieldKind kind, HostPromptFieldValue answer) => answer switch
    {
        HostPromptFieldValue.Text text when kind == HostPromptFieldKind.Int32 =>
            int.Parse(text.Value, NumberStyles.Integer, CultureInfo.InvariantCulture),
        HostPromptFieldValue.Text text => text.Value,
        HostPromptFieldValue.Boolean boolean => boolean.Value,
        HostPromptFieldValue.Secret secret => secret.Value,
        HostPromptFieldValue.Credential credential => new PSCredential(credential.UserName, credential.Password),
        _ => throw new HostException("The host received an invalid input field reply.")
    };

    private static Array ReadHostFieldItems(Type collectionType, HostPromptFieldKind kind, IReadOnlyList<HostPromptFieldValue> items)
    {
        var values = Array.CreateInstance(collectionType.GetElementType()!, items.Count);
        for (var index = 0; index < items.Count; index++)
        {
            values.SetValue(ReadHostFieldValue(kind, items[index]), index);
        }
        return values;
    }

    private static bool IsSupportedHostFieldDefault(HostPromptFieldKind kind, object? value, Type? collectionType)
    {
        if (collectionType is null)
        {
            return IsSupportedHostScalarDefault(kind, value);
        }

        if (value is not Array array || array.GetType() != collectionType ||
            array.Length > HostPromptRequest.MaximumCollectionItems)
        {
            return false;
        }
        var objectArray = collectionType == typeof(object[]);
        foreach (var element in array)
        {
            if (element is not null && !(objectArray ? IsSupportedHostObjectDefault(element) : IsSupportedHostScalarDefault(kind, element)))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsSupportedHostObjectDefault(object value) => value switch
    {
        string text => IsHostFieldLine(text),
        bool or char or byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal => true,
        SecureString => true,
        PSCredential => IsSupportedHostScalarDefault(HostPromptFieldKind.Credential, value),
        _ => false
    };

    private static bool IsSupportedHostScalarDefault(HostPromptFieldKind kind, object? value) => kind switch
    {
        HostPromptFieldKind.Text => value is string text && IsHostFieldLine(text),
        HostPromptFieldKind.Int32 => value is int,
        HostPromptFieldKind.Boolean => value is bool,
        HostPromptFieldKind.SecureText => value is SecureString,
        HostPromptFieldKind.Credential => ReferenceEquals(value, PSCredential.Empty) ||
            value is PSCredential { UserName.Length: > 0, Password: not null },
        _ => false
    };

    private static object ReadHostFieldDefault(object value, List<SecureString> selectedSecrets)
    {
        if (value is SecureString secret)
        {
            var copy = CopyHostFieldSecret(secret);
            selectedSecrets.Add(copy);
            return copy;
        }
        if (value is PSCredential credential && !ReferenceEquals(credential, PSCredential.Empty))
        {
            var copy = CopyHostFieldSecret(credential.Password);
            selectedSecrets.Add(copy);
            return new PSCredential(credential.UserName, copy);
        }
        if (value is Array array)
        {
            // Clone before processing elements so user code cannot swap in unvalidated default objects mid-copy.
            var copy = (Array)array.Clone();
            for (var index = 0; index < copy.Length; index++)
            {
                if (copy.GetValue(index) is { } element)
                {
                    if (!IsSupportedHostObjectDefault(element))
                    {
                        throw new HostException("An input field's default array is no longer valid.");
                    }
                    copy.SetValue(ReadHostFieldDefault(element, selectedSecrets), index);
                }
            }
            return copy;
        }
        return value;
    }

    // A reply either validates and transfers all values, or none. The UI owns its originals throughout.
    private static bool TryAcceptHostFields(PendingHostPrompt pending, HostPromptResponse.Fields response)
    {
        var fields = pending.Request.Fields;
        if (response.Values is not { } values || values.Count != fields.Count)
        {
            return false;
        }

        var accepted = new List<HostPromptFieldValue>(fields.Count);
        var transferred = false;
        try
        {
            for (var index = 0; index < fields.Count; index++)
            {
                var value = CopyHostFieldValue(fields[index], values[index]);
                if (value is null)
                {
                    return false;
                }
                accepted.Add(value);
            }

            transferred = pending.Reply.TrySetResult(new HostPromptResponse.Fields(accepted.AsReadOnly()));
            return transferred;
        }
        catch (HostException)
        {
            return false;
        }
        finally
        {
            if (!transferred)
            {
                DisposeHostFieldSecrets(accepted);
            }
        }
    }

    private static HostPromptFieldValue? CopyHostFieldValue(HostPromptField field, HostPromptFieldValue answer)
    {
        if (answer is HostPromptFieldValue.Default)
        {
            return field.HasDefault ? answer : null;
        }
        if (answer is HostPromptFieldValue.Omit)
        {
            return !field.IsRequired && !field.HasDefault ? answer : null;
        }
        if (!field.IsCollection)
        {
            return CopyHostScalar(field.Kind, answer);
        }
        if (answer is not HostPromptFieldValue.Items { Values: { Count: var count } items } ||
            count is < 0 or > HostPromptRequest.MaximumCollectionItems)
        {
            return null;
        }

        var copies = new List<HostPromptFieldValue>(count);
        var completed = false;
        try
        {
            foreach (var item in items)
            {
                if (copies.Count == HostPromptRequest.MaximumCollectionItems || CopyHostScalar(field.Kind, item) is not { } copy)
                {
                    return null;
                }
                copies.Add(copy);
            }
            completed = true;
            return new HostPromptFieldValue.Items(copies.AsReadOnly());
        }
        finally
        {
            if (!completed)
            {
                DisposeHostFieldSecrets(copies);
            }
        }
    }

    private static HostPromptFieldValue? CopyHostScalar(HostPromptFieldKind kind, HostPromptFieldValue answer) => answer switch
    {
        HostPromptFieldValue.Text text when kind == HostPromptFieldKind.Text && IsHostFieldLine(text.Value) => text,
        HostPromptFieldValue.Text text when kind == HostPromptFieldKind.Int32 && IsHostFieldLine(text.Value) &&
            int.TryParse(text.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) => text,
        HostPromptFieldValue.Boolean boolean when kind == HostPromptFieldKind.Boolean => boolean,
        HostPromptFieldValue.Secret { Value: { } secret } when kind == HostPromptFieldKind.SecureText =>
            new HostPromptFieldValue.Secret(CopyHostFieldSecret(secret)),
        HostPromptFieldValue.Credential { Password: { } password } credential when kind == HostPromptFieldKind.Credential &&
            HostPromptCredential.IsValidUserName(credential.UserName, validateSyntax: true) =>
            new HostPromptFieldValue.Credential(credential.UserName, CopyHostFieldSecret(password)),
        _ => null
    };

    private static bool IsHostFieldLine(string? text) => text is { Length: <= HostPromptRequest.MaximumInputLength } &&
        !text.AsSpan().ContainsAny('\r', '\n', '\0');

    private static SecureString CopyHostFieldSecret(SecureString secret)
    {
        try
        {
            if (secret.Length <= HostPromptRequest.MaximumInputLength)
            {
                var copy = secret.Copy();
                if (copy.Length <= HostPromptRequest.MaximumInputLength)
                {
                    copy.MakeReadOnly();
                    return copy;
                }
                copy.Dispose();
            }
        }
        catch (ObjectDisposedException)
        {
            throw new HostException("An input field's secure value is no longer available.");
        }
        throw new HostException("An input field's secure value is too long.");
    }

    private static void DisposeHostFieldSecrets(IEnumerable<HostPromptFieldValue> values)
    {
        foreach (var value in values)
        {
            switch (value)
            {
                case HostPromptFieldValue.Secret secret:
                    secret.Value.Dispose();
                    break;
                case HostPromptFieldValue.Credential credential:
                    credential.Password.Dispose();
                    break;
                case HostPromptFieldValue.Items items:
                    DisposeHostFieldSecrets(items.Values);
                    break;
            }
        }
    }
}
