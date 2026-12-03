using System.Collections;
using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Management.Automation.Language;
using System.Reflection;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class PowerShellCollectionSignatures
{
    private static readonly PropertyInfo? Adapter = typeof(PSObject).GetProperty("InternalAdapter",
        BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly Type? DotNetAdapter = typeof(PSObject).Assembly.GetType("System.Management.Automation.DotNetAdapter");

    internal static string? CanonicalName(string name) => name.ToUpperInvariant() switch
    {
        "WHERE" => "Where",
        "PSWHERE" => "PSWhere",
        "FOREACH" => "ForEach",
        "PSFOREACH" => "PSForEach",
        _ => null
    };

    internal static bool SupportsReceiver(Type type, object? stored) =>
        type.IsArray || stored is not null && type.Assembly == typeof(List<>).Assembly && type != typeof(string) &&
        typeof(IEnumerable).IsAssignableFrom(type) && !typeof(IDictionary).IsAssignableFrom(type);

    internal static bool IsUnshadowedIntrinsic(Type type, string name)
    {
        object? sample = type == typeof(ArrayList) ? new ArrayList() :
            type == typeof(Collection<PSObject>) ? new Collection<PSObject>() : null;
        return (sample is not null || type == typeof(object[])) &&
            TryReadMember(type, sample, name, out var member) && member is null;
    }

    internal static bool TryReadMember(Type type, object? stored, string name, out PSMemberInfo? member)
    {
        member = null;
        if (Adapter is null || DotNetAdapter is null)
        {
            return false;
        }

        // A literal/cast array has a proved type, even when computing its elements would execute code.
        var value = stored ?? Array.CreateInstance(type.GetElementType()!, new int[type.GetArrayRank()]);
        var target = PSObject.AsPSObject(value);
        try
        {
            // ETS can install a user adapter even for an array. Read only the SDK's adapter identity,
            // and check a fresh wrapper as a previously used instance can cache an older adapter.
            var fresh = new PSObject(target.BaseObject);
            if (Adapter.GetValue(fresh)?.GetType() != DotNetAdapter || Adapter.GetValue(target)?.GetType() != DotNetAdapter)
            {
                return false;
            }
            member = target.Members[name];
            return true;
        }
        catch (TargetInvocationException)
        {
            return false;
        }
    }

    internal static CommandSignatureHelp Project(MethodSignatureContext call, string name, string receiver,
        CommandSignatureSource source)
    {
        var sets = new List<CommandSignatureSet>();
        var selected = 0;
        if (name is "Where" or "PSWhere")
        {
            Add("scriptblock expression [, WhereOperatorSelectionMode mode [, int numberToReturn]]", false,
                Parameter("expression", "scriptblock", 0),
                Parameter("mode", "WhereOperatorSelectionMode", 1, required: false),
                Parameter("numberToReturn", "int", 2, required: false));
        }
        else
        {
            // Only literal syntax narrows these forms. A string could be a property or a method;
            // do not inspect collection elements or evaluate a draft expression to decide which.
            var first = call.Call.Arguments is { Count: > 0 } arguments ? arguments[0] : null;
            var group = first switch
            {
                ScriptBlockExpressionAst => "script",
                TypeExpressionAst => "type",
                StringConstantExpressionAst or ExpandableStringExpressionAst => "name",
                _ => null
            };
            if (group is null or "script")
            {
                var expression = Parameter("expression", "scriptblock", 0);
                Add("scriptblock expression", false, expression);
                Add("scriptblock expression, params object[] arguments", true, expression, Parameter("arguments", "object[]", 1));
            }
            if (group is null or "type")
            {
                Add("type convertToType", false, Parameter("convertToType", "type", 0));
            }
            if (group is null or "name")
            {
                var property = Parameter("propertyName", "string", 0);
                var method = Parameter("methodName", "string", 0);
                Add("string propertyName", false, property);
                Add("string propertyName, params object[] newValue", true, property, Parameter("newValue", "object[]", 1));
                Add("string methodName", false, method);
                Add("string methodName, params object[] arguments", true, method, Parameter("arguments", "object[]", 1));
            }
            var compatible = sets.FindIndex(set => set.ActiveParameter is not null);
            selected = compatible < 0 ? 0 : compatible;
        }

        return new(name, call.Name, receiver, sets, selected, source)
        {
            IsPowerShellMethod = true,
            InvocationStartOffset = call.Call.Expression.Extent.StartOffset,
            InvocationNameEndOffset = call.OpenEnd
        };

        void Add(string arguments, bool variadic, params CommandSignatureParameter[] parameters)
        {
            var syntax = $"{name}({arguments})";
            var active = call.ArgumentIndex < parameters.Length ? parameters[call.ArgumentIndex] :
                variadic ? parameters[^1] : null;
            sets.Add(new(syntax, syntax, false, active?.Name, parameters));
        }
    }

    private static CommandSignatureParameter Parameter(string name, string type, int position, bool required = true) =>
        new(name, type, required, position, TakesPipelineInput: false);
}
