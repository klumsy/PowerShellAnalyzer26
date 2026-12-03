using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class CommandBuilderUiTests
{
    [AvaloniaFact]
    public async Task ReviewsArrayLiteralsAndSwitchesWithoutRunningThenLoadsTheExactReplDraft()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var owner = shell.ViewModel;
        var runspace = owner.SelectedRunspace!;
        var session = Assert.IsType<PowerShellSession>(runspace.Session);
        await SetUpAsync(session);
        var request = runspace.LatestExecutionRequestId;
        var history = runspace.CaptureCommandHistory().Count;
        var builder = Open(shell.Window);
        builder.Width = 540;
        builder.Height = 410;
        var model = await LoadAsync(builder, "psa-build");
        Assert.Equal("ByName", model.SelectedSet?.Name);
        Assert.False(model.CanSubmit);
        Assert.Equal("Invoke-PsaBuilderSample", model.Signature?.CommandName);
        var file = FindField<TextBox>(builder, "Name");
        var enabled = FindField<TextBox>(builder, "Enabled");
        var check = FindField<CheckBox>(builder, "Include Quiet");
        file.Text = "North relay\nEngineer's bench";
        enabled.Text = "false";
        var point = check.TranslatePoint(new Point(check.Bounds.Width / 2, check.Bounds.Height / 2), builder)!.Value;
        builder.MouseDown(point, MouseButton.Left);
        builder.MouseUp(point, MouseButton.Left);
        Assert.True(check.IsChecked);
        const string expected = "psa-build -Name @('North relay', 'Engineer''s bench') -Enabled $false -Quiet";
        Assert.Equal(expected, builder.FindControl<TextBox>("CommandPreview")!.Text);
        Assert.True(file.Bounds.Width > 190);
        Assert.True(builder.FindControl<Button>("OpenCommandDraftButton")!.Bounds.Width > 60);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(builder, "command-builder-parameter-set.png", shell.ContentRoot)));
        Click(builder, "LoadCommandDraftButton");
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        await UiTestHost.WaitForAsync(() => !builder.IsVisible && workspace.CommandEntryHasFocus);
        Assert.Equal(expected, runspace.CommandText);
        Assert.Equal(expected.Length, workspace.FindControl<TextBox>("CommandBox")!.CaretIndex);
        Assert.Equal(request, runspace.LatestExecutionRequestId);
        Assert.Equal(history, runspace.CaptureCommandHistory().Count);
        Assert.Equal(0, ReadCounter(session, "psaBuilderDynamicRuns"));
        Assert.Equal(0, ReadCounter(session, "psaBuilderBodyRuns"));

        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        Assert.Contains("North relay;Engineer's bench|False|True", runspace.ConsoleTranscript);
        Assert.Equal(1, ReadCounter(session, "psaBuilderDynamicRuns"));
        Assert.Equal(1, ReadCounter(session, "psaBuilderBodyRuns"));
    }

    [AvaloniaFact]
    public async Task EnterLoadsABuiltInButAnEditedReplDraftCannotBeReplaced()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = shell.ViewModel.SelectedRunspace!;
        var builder = Open(shell.Window);
        var input = builder.FindControl<TextBox>("CommandNameBox")!;
        Assert.True(input.IsFocused);
        input.Text = "Get-Process";
        input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        var model = Assert.IsType<CommandBuilderViewModel>(builder.DataContext);
        await UiTestHost.WaitForAsync(() => model.HasSignature && !model.IsWorking);
        Assert.True(model.CanSubmit);
        Assert.Equal("Get-Process", model.Preview);
        Assert.True(builder.FindControl<ComboBox>("ParameterSetsBox")!.IsFocused);

        runspace.CommandText = "Unfinished draft";
        Click(builder, "LoadCommandDraftButton");
        Assert.True(builder.IsVisible);
        Assert.Empty(model.Preview);
        Assert.Contains("runspace changed", model.Status);
        Assert.Equal("Unfinished draft", runspace.CommandText);
    }

    [AvaloniaFact]
    public async Task ChangesParameterSetAndCreatesAnUntitledScriptWithoutOverwritingTheCommandBar()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var owner = shell.ViewModel;
        var runspace = owner.SelectedRunspace!;
        await SetUpAsync(Assert.IsType<PowerShellSession>(runspace.Session));
        runspace.CommandText = "Get-Process -Name";
        var original = owner.SelectedDocument!;
        var builder = Open(shell.Window);
        var model = await LoadAsync(builder, "psa-build");
        Assert.False(builder.FindControl<Button>("LoadCommandDraftButton")!.IsVisible);
        FindField<TextBox>(builder, "Name").Text = "Keep this out of the other set";
        var sets = builder.FindControl<ComboBox>("ParameterSetsBox")!;
        var idSet = model.ParameterSets.Single(set => set.Name == "ById");
        var nameSet = model.SelectedSet;
        sets.SelectedItem = idSet;
        await UiTestHost.WaitForAsync(() => model.SelectedSet?.Name == "ById");
        FindField<TextBox>(builder, "Id").Text = "2147483648";
        Assert.False(model.CanSubmit);
        FindField<TextBox>(builder, "Id").Text = "42";
        Assert.True(model.CanSubmit);
        sets.SelectedItem = nameSet;
        Assert.Contains("Keep this out of the other set", model.Preview);
        sets.SelectedItem = idSet;
        Assert.Equal("psa-build -Id '42'", model.Preview);
        Click(builder, "OpenCommandDraftButton");
        var area = shell.Window.FindControl<DocumentAreaView>("DocumentArea")!;
        await UiTestHost.WaitForAsync(() => !builder.IsVisible && owner.SelectedDocument != original && area.ActiveEditorHasFocus());
        Assert.Equal("psa-build -Id '42'" + Environment.NewLine, owner.SelectedDocument!.Text);
        Assert.True(owner.SelectedDocument.IsDirty);
        Assert.Null(owner.SelectedDocument.SourcePath);
        Assert.Equal("Get-Process -Name", runspace.CommandText);
    }

    [AvaloniaFact]
    public async Task RejectsAReboundAliasAndClosesOnRunspaceChange()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var owner = shell.ViewModel;
        var runspace = owner.SelectedRunspace!;
        await owner.NewRunspaceCommand.ExecuteAsync(null);
        var other = owner.SelectedRunspace!;
        owner.SelectedRunspace = runspace;
        var session = Assert.IsType<PowerShellSession>(runspace.Session);
        await SetUpAsync(session);
        var builder = Open(shell.Window);
        var model = await LoadAsync(builder, "psa-build");
        model.Fields.Single(row => row.Name == "Name").Value = "Test";
        await RunAsync(session, "Set-Alias psa-build Get-Process -Scope Global");
        Click(builder, "LoadCommandDraftButton");
        await UiTestHost.WaitForAsync(() => !model.IsWorking && model.Signature is null);
        Assert.Contains("reviewed command changed", model.Status);
        Assert.Empty(runspace.CommandText);
        var name = builder.FindControl<TextBox>("CommandNameBox")!;
        name.Text = "Get-Process; Write-Output unsafe";
        Click(builder, "LoadCommandButton");
        Assert.Contains("without arguments", model.Status);
        owner.SelectedRunspace = other;
        Assert.False(builder.IsVisible);
        Assert.Empty(other.CommandText);
    }

    private static CommandBuilderWindow Open(Window owner)
    {
        owner.FindControl<MenuItem>("CommandBuilderMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return Assert.Single(owner.OwnedWindows.OfType<CommandBuilderWindow>());
    }

    private static async Task<CommandBuilderViewModel> LoadAsync(CommandBuilderWindow builder, string name)
    {
        var model = Assert.IsType<CommandBuilderViewModel>(builder.DataContext);
        var input = builder.FindControl<TextBox>("CommandNameBox")!;
        Assert.True(input.IsFocused);
        input.Text = name;
        Click(builder, "LoadCommandButton");
        await UiTestHost.WaitForAsync(() => !model.IsWorking);
        Assert.True(model.HasSignature, model.Status);
        await UiTestHost.WaitForAsync(() => builder.GetVisualDescendants().OfType<TextBox>()
            .Any(box => AutomationProperties.GetName(box) == "Name"));
        return model;
    }

    private static T FindField<T>(Window builder, string label) where T : Control =>
        Assert.Single(builder.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetName(control) == label);

    private static void Click(Window builder, string id) =>
        builder.FindControl<Button>(id)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static int ReadCounter(PowerShellSession session, string name) =>
        Assert.IsType<int>(session.NativeRunspace.SessionStateProxy.GetVariable(name));

    private static Task SetUpAsync(PowerShellSession session) => RunAsync(session, """
        $global:psaBuilderBodyRuns = $global:psaBuilderDynamicRuns = 0
        function global:Invoke-PsaBuilderSample {
            [CmdletBinding(DefaultParameterSetName = 'ByName')]
            param(
                [Parameter(Mandatory, ParameterSetName = 'ByName')][string[]] $Name,
                [Parameter(Mandatory, ParameterSetName = 'ById')][int] $Id,
                [bool] $Enabled,
                [switch] $Quiet
            )
            dynamicparam {
                $global:psaBuilderDynamicRuns++
                [System.Management.Automation.RuntimeDefinedParameterDictionary]::new()
            }
            process {
                $global:psaBuilderBodyRuns++
                if ($PSCmdlet.ParameterSetName -eq 'ByName') { "$( $Name -join ';' )|$Enabled|$Quiet" }
                else { "id=$Id" }
            }
        }
        Set-Alias psa-build Invoke-PsaBuilderSample -Scope Global
        """);

    private static async Task RunAsync(PowerShellSession session, string script)
    {
        var token = TestContext.Current.CancellationToken;
        var events = await session.ExecuteAsync(new ExecutionRequest(script), token);
        await foreach (var item in events.ReadAllAsync(token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
            if (item is ExecutionCompletedEvent completed) Assert.Empty(completed.Summary.Errors);
        }
    }
}
