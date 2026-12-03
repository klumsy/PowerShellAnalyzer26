using System.Reflection;
using Avalonia.Headless.XUnit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ProviderStartupStatusUiTests
{
    [AvaloniaFact]
    public async Task BackgroundProviderDiscoveryDoesNotReplaceTheSaveConflict()
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("psa-provider-status-");
        var path = Path.Combine(folder.FullName, "Relay.ps1");
        var sessions = new DelayedDrives();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices:
            services => services.AddSingleton<IPowerShellSessionManager>(sessions));
        var vm = shell.ViewModel;
        var runspace = vm.SelectedRunspace!;
        try
        {
            await sessions.Started.Task.WaitAsync(token);
            await File.WriteAllTextAsync(path, "42", token);
            await vm.OpenDocumentFromPathAsync(path, token);
            var document = vm.SelectedDocument!;
            document.Text = "43";
            await File.WriteAllTextAsync(path, "44", token);
            await vm.SaveSelectedDocumentAsync(token);
            var conflict = vm.StatusText;
            Assert.StartsWith("Save conflict: Relay.ps1", conflict);
            sessions.Release.TrySetResult();
            await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
            Assert.Equal(conflict, vm.StatusText);
            Assert.True(document.IsDirty);
            Assert.Equal("43", document.Text);
            Assert.Equal("44", await File.ReadAllTextAsync(path, token));

            await vm.RefreshProvidersCommand.ExecuteAsync(null);
            Assert.StartsWith("Loaded ", vm.StatusText);
        }
        finally
        {
            sessions.Release.TrySetResult();
            folder.Delete(recursive: true);
        }
    }

    private sealed class DelayedDrives : IPowerShellSessionManager
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken)
        {
            var session = DispatchProxy.Create<IPowerShellSession, DelayedDrivesProxy>();
            ((DelayedDrivesProxy)(object)session).Initialize(new PowerShellSession(name), () =>
            {
                Started.TrySetResult();
                return Release.Task;
            });
            return Task.FromResult(session);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public class DelayedDrivesProxy : DispatchProxy
    {
        private PowerShellSession _session = null!;
        private Func<Task> _wait = null!;

        internal void Initialize(PowerShellSession session, Func<Task> wait) => (_session, _wait) = (session, wait);

        protected override object? Invoke(MethodInfo? method, object?[]? arguments) =>
            method?.Name == nameof(IPowerShellSession.GetDrivesAsync) && arguments is [CancellationToken token]
                ? GetDrivesAsync(token)
                : method?.Invoke(_session, arguments);

        private async Task<IReadOnlyList<ProviderEntry>> GetDrivesAsync(CancellationToken token)
        {
            await _wait().WaitAsync(token);
            return await _session.GetDrivesAsync(token);
        }
    }
}
