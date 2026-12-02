using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using WorkbenchApp = PowerShellAnalyzer.App.App;

namespace PowerShellAnalyzer.Tests;

public sealed class ReleaseConsoleAutomationTests
{
    [Fact]
    public void SmokeProfileIsAnExplicitAbsolutePath()
    {
        var root = Path.Combine(Path.GetTempPath(), $"psa-profile-test-{Guid.NewGuid():N}");
        var overridePath = Path.Combine(root, "unused", "..", "Profile");
        Assert.Equal(Path.Combine(root, "Profile"), WorkbenchApp.ResolveProfileRoot(overridePath));
        Assert.False(Directory.Exists(root));
        Assert.Throws<ArgumentException>(() => WorkbenchApp.ResolveProfileRoot(Path.Combine("relative", "Profile")));
    }

    [AvaloniaFact]
    public async Task PackagedSmokeProbeUsesTheStableConsoleInputRunAndOutputSurfaces()
    {
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1080;
        window.Height = 720;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var input = Assert.Single(window.GetVisualDescendants().OfType<TextBox>(),
            box => AutomationProperties.GetAutomationId(box) == "PsaConsoleInput");
        var inputPeer = ControlAutomationPeer.CreatePeerForElement(input);
        Assert.Equal("Command", inputPeer.GetName());
        var run = Assert.Single(window.GetVisualDescendants().OfType<Button>(),
            button => AutomationProperties.GetAutomationId(button) == "PsaConsoleRun");
        var line = (await File.ReadAllTextAsync(
            Path.Combine(shell.ContentRoot, "eng", "windows", "NativeSmokeProbe.ps1"), token)).TrimEnd();
        var value = Assert.IsAssignableFrom<IValueProvider>(inputPeer.GetProvider<IValueProvider>());
        value.SetValue(line);
        Assert.Equal(line, value.Value);
        await UiTestHost.WaitForAsync(() => run.IsEffectivelyEnabled && run.Bounds.Height > 0);
        var runPeer = ControlAutomationPeer.CreatePeerForElement(run);
        Assert.Equal("Run", runPeer.GetName());
        Assert.IsAssignableFrom<IInvokeProvider>(runPeer.GetProvider<IInvokeProvider>()).Invoke();

        const string expected = "psa-native-42-Core-FileSystem";
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && window.GetVisualDescendants().OfType<TextBlock>()
            .Any(output => output.IsEffectivelyVisible && AutomationProperties.GetAutomationId(output) == "PsaConsoleOutput" &&
                           ControlAutomationPeer.CreatePeerForElement(output).GetName().Trim() == expected));
        Assert.Contains(expected, runspace.ConsoleTranscript, StringComparison.Ordinal);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "release-console-automation-contract.png", shell.ContentRoot)));
    }
}
