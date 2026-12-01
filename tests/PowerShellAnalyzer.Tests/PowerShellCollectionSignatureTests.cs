using System.Collections.ObjectModel;
using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class PowerShellCollectionSignatureTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("(1..8).Where(<caret>)", "Where", "expression", 0, 1)]
    [InlineData("(,7).Where(<caret>)", "Where", "expression", 0, 1)]
    [InlineData("(@(3, 4)).PSWhere({ $_ -gt 3 }, <caret>)", "PSWhere", "mode", 1, 1)]
    [InlineData("([int[]](1, 2)).Where({ $_ -gt 0 }, 'First', <caret>)", "Where", "numberToReturn", 2, 1)]
    [InlineData("@(1, 2).ForEach(<caret>)", "ForEach", "expression", 0, 7)]
    [InlineData("@(1, 2).ForEach([long]<caret>)", "ForEach", "convertToType", 0, 1)]
    [InlineData("@(1, 2).PSForEach({ param($a, $b) $_ }, 1, <caret>)", "PSForEach", "arguments", 1, 2)]
    [InlineData("('one','two').ForEach('PadLeft', <caret>)", "ForEach", "newValue", 1, 4)]
    public async Task CollectionSyntaxSelectsARelevantFormAndHighlightsTheCurrentParameter(string marked,
        string method, string parameter, int position, int forms)
    {
        await using var session = new PowerShellSession("collection-signature-literals");
        var caret = marked.IndexOf("<caret>", StringComparison.Ordinal);
        var draft = marked.Replace("<caret>", string.Empty, StringComparison.Ordinal);
        var help = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(draft, caret, Token));
        Assert.True(help.IsPowerShellMethod);
        Assert.True(help.IsMethodSignature);
        Assert.False(help.IsDotNetMethod);
        Assert.Equal(method, help.CommandName);
        Assert.Equal(forms, help.Signatures.Count);
        Assert.Equal('(', draft[help.InvocationNameEndOffset!.Value - 1]);
        var signature = help.Signatures[help.SelectedIndex];
        Assert.Equal(parameter, signature.ActiveParameter);
        Assert.Equal(position, Assert.Single(signature.Parameters, item => item.Name == parameter).Position);
        if (parameter == "newValue")
        {
            Assert.Contains(help.Signatures, set => set.ActiveParameter == "arguments");
        }
    }

    [Fact]
    public async Task StoredCollectionsFollowNativeCompletionButRealClrAndPowerShellMembersTakePrecedence()
    {
        await using var session = new PowerShellSession("collection-signature-live");
        await RunAsync(session, """
            $global:samples = [int[]](18, 23, 28)
            $global:list = [System.Collections.Generic.List[int]]::new()
            $global:signatureHits = 0
            """);
        const string prefix = "$samples.PSWhe";
        var native = Assert.Single(await session.CompleteAsync(prefix, prefix.Length, Token), item => item.ListItemText == "PSWhere");
        Assert.Equal(CompletionKind.Method, native.Kind);
        Assert.Contains("numberToReturn", native.ToolTip);
        var help = Assert.IsType<CommandSignatureHelp>(await MethodAsync("$samples." + native.CompletionText));
        Assert.True(help.IsPowerShellMethod);
        Assert.StartsWith("PSWhere(", Assert.Single(help.Signatures).Syntax);
        Assert.Equal("int[]", help.ModuleName);
        var original = Assert.IsType<CommandSignatureHelp>(await MethodAsync("$list.ForEach("));
        Assert.True(original.IsDotNetMethod);
        Assert.False(original.IsPowerShellMethod);
        Assert.Contains("System.Action[int]", Assert.Single(original.Signatures).Syntax);
        Assert.True(Assert.IsType<CommandSignatureHelp>(await MethodAsync("$list.PSForEach(")).IsPowerShellMethod);

        await RunAsync(session, """
            $global:shadowed = [int[]](1, 2)
            $global:shadowed = Add-Member -InputObject $global:shadowed -MemberType ScriptMethod -Name PSWhere -Value {
                $global:signatureHits++; throw 'unexpected invocation'
            } -PassThru
            Update-TypeData -TypeName System.Int32[] -MemberType ScriptProperty -MemberName Where -Value {
                $global:signatureHits++; throw 'unexpected getter'
            } -Force
            """);
        Assert.Null(await MethodAsync("$shadowed.PSWhere("));
        Assert.Null(await MethodAsync("$samples.Where("));
        Assert.Null(await MethodAsync("([int[]](1, 2)).Where("));
        Assert.True(Assert.IsType<CommandSignatureHelp>(await MethodAsync("$samples.PSWhere(")).IsPowerShellMethod);
        await RunAsync(session, "if ($global:signatureHits -ne 0) { throw 'Signature inspected a live value' }");

        Task<CommandSignatureHelp?> MethodAsync(string draft) =>
            session.GetMethodOpeningSignatureHelpAsync(draft, draft.Length, stop: null, Token);
    }

    [Fact]
    public async Task ArrayShapeInferenceNeverEvaluatesElementsOrInvokesCompletionAndDeclinesUnknownReceivers()
    {
        await using var session = new PowerShellSession("collection-signature-inert");
        await RunAsync(session, """
            $global:reads = 0
            function TabExpansion2 { $global:reads++; throw 'signature must not run a completer' }
            function Get-Receiver { $global:reads++; throw 'do not evaluate' }
            $global:holder = [pscustomobject]@{}
            Add-Member -InputObject $holder -MemberType ScriptProperty -Name Values -Value { $global:reads++; 1, 2 }
            $global:dictionary = @{ Station = 2 }
            """);
        var opening = Assert.IsType<CommandSignatureHelp>(await Query("@(Get-Receiver).Where("));
        Assert.Equal("expression", Assert.Single(opening.Signatures).ActiveParameter);
        foreach (var text in new[] { "(Get-Receiver).Where(", "$holder.Values.Where(", "$dictionary.Where(",
            "'relay'.ForEach(", "$notDefined.PSForEach(", "@(1, 2).Where[int](", "@(1, 2).$method(" })
        {
            Assert.Null(await Query(text));
        }
        await RunAsync(session, "if ($global:reads -ne 0) { throw 'Signature evaluated draft code' }");

        Task<CommandSignatureHelp?> Query(string draft) =>
            session.GetMethodOpeningSignatureHelpAsync(draft, draft.Length, stop: null, Token);
    }

    [Fact]
    public async Task CustomAdapterCannotRunEvenWhenAnExistingWrapperPreviouslyUsedTheClrAdapter()
    {
        await using var session = new PowerShellSession("collection-signature-custom-adapter");
        await RunAsync(session, "$global:samples = [long[]](3, 4)");
        Assert.NotNull(await Query("$samples.PSWhere("));
        await RunAsync(session, "Update-TypeData -TypeName System.Int64[] -TypeAdapter " +
            "([PowerShellAnalyzer.Tests.PowerShellCollectionSignatureTests+RecordingAdapter]) -Force");
        var callbacks = RecordingAdapter.Callbacks;
        Assert.Null(await Query("$samples.PSWhere("));
        Assert.Null(await Query("([long[]](1, 2)).Where("));
        Assert.Equal(callbacks, RecordingAdapter.Callbacks);
        Assert.NotNull(await Query("@(1, 2).Where("));

        Task<CommandSignatureHelp?> Query(string draft) =>
            session.GetMethodOpeningSignatureHelpAsync(draft, draft.Length, stop: null, Token);
    }

    public sealed class RecordingAdapter : PSPropertyAdapter
    {
        private static int _callbacks;
        public static int Callbacks => Volatile.Read(ref _callbacks);
        public override Collection<string> GetTypeNameHierarchy(object baseObject) =>
            Count(new Collection<string> { baseObject.GetType().FullName! });
        public override Collection<PSAdaptedProperty> GetProperties(object baseObject) => Count(new Collection<PSAdaptedProperty>());
        public override PSAdaptedProperty GetProperty(object baseObject, string propertyName) => Count<PSAdaptedProperty>(null!);
        public override bool IsGettable(PSAdaptedProperty adaptedProperty) => Count(false);
        public override bool IsSettable(PSAdaptedProperty adaptedProperty) => Count(false);
        public override object GetPropertyValue(PSAdaptedProperty adaptedProperty) => Count<object>(null!);
        public override string GetPropertyTypeName(PSAdaptedProperty adaptedProperty) => Count("object");
        public override void SetPropertyValue(PSAdaptedProperty adaptedProperty, object value) => Count(false);

        private static T Count<T>(T value)
        {
            Interlocked.Increment(ref _callbacks);
            return value;
        }
    }

    private static async Task RunAsync(PowerShellSession session, string script)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(script), Token);
        await foreach (var entry in events.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(entry);
        }
    }
}
