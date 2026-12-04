using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.ReleaseVerification;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyWindowsWorkbenchKeysAsync(MainWindow window, MainWindowViewModel owner, RunspaceTabViewModel runspace)
    {
        Require(window.TryGetPlatformHandle() is { HandleDescriptor: "HWND" }, "This replay needs a Win32 window.");
        var handle = window.TryGetPlatformHandle()!.Handle;
        var process = Environment.ProcessId;
        window.Width = 980;
        window.Height = 660;
        window.Activate();
        await WaitUntilAsync(() => window.IsActive && !runspace.IsStartingProfile && !runspace.IsBusy &&
            NativeWindowsKeyboard.TryActivate(handle, process));
        _report["Input"] = "Win32 SendInput scan codes; automation peers and focus calls for fixture setup";
        _report["RenderScaling"] = window.RenderScaling;

        await VerifyPipelineModuleAsync(window, owner, runspace, SendAsync);
        await VerifyProviderTreeKeyboardAsync(window, owner, runspace, SubmitAsync, SendAsync, "win32");

        async Task SubmitAsync(string script, int expectedRows)
        {
            var input = FindById<TextBox>(window, "PsaConsoleInput");
            var revision = runspace.ExecutionRevision;
            Peer<IValueProvider>(input).SetValue(script);
            var run = FindById<Button>(window, "PsaConsoleRun");
            await WaitUntilAsync(() => run.IsEffectivelyEnabled);
            Invoke(run);
            await WaitUntilAsync(() => !runspace.IsBusy && runspace.ExecutionRevision > revision &&
                runspace.ResultRows.Count == expectedRows);
        }

        Task SendAsync(Key key, KeyModifiers modifiers)
        {
            var code = key switch
            {
                Key.Space => 0x39,
                Key.Tab => 0x0f,
                Key.F5 => 0x3f,
                Key.F12 => 0x58,
                Key.S => 0x1f,
                Key.Enter => 0x1c,
                Key.PageDown => 0xe051,
                Key.C => 0x2e,
                Key.End => 0xe04f,
                Key.Home => 0xe047,
                _ => throw new ArgumentOutOfRangeException(nameof(key))
            };
            ushort[] scanCodes = modifiers switch
            {
                KeyModifiers.None => [(ushort)code],
                KeyModifiers.Control => [0x1d, (ushort)code],
                KeyModifiers.Alt => [0x38, (ushort)code],
                _ => throw new ArgumentOutOfRangeException(nameof(modifiers))
            };
            Require(window.IsActive && NativeWindowsKeyboard.IsForeground(handle, process),
                $"Windows focus left the test window before {modifiers}+{key}.");
            Console.WriteLine($"Win32: {modifiers}+{key}");
            NativeWindowsKeyboard.Chord(handle, process, scanCodes, 1);
            return Task.CompletedTask;
        }
    }
}
