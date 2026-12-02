using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PowerShellAnalyzer.App;

internal enum StartupPlatform { Windows, MacOS, Linux, Other }
internal sealed class RunspaceStartupException(Exception cause) : Exception("Could not create the embedded PowerShell runspace.", cause);

internal sealed record StartupFailure(string Headline, string Guidance)
{
    internal const int ExitCode = 78;
    internal const string ProductTitle = "PowerShell Analyzer 2026";
    private const string Reextract = "Release ZIPs include .NET and PowerShell. Download the ZIP for your operating system and processor, extract it completely, and open the launcher from the extracted folder.";

    internal static StartupPlatform CurrentPlatform => OperatingSystem.IsWindows() ? StartupPlatform.Windows :
        OperatingSystem.IsMacOS() ? StartupPlatform.MacOS : OperatingSystem.IsLinux() ? StartupPlatform.Linux : StartupPlatform.Other;

    internal static StartupFailure Describe(Exception error, StartupPlatform platform)
    {
        var causes = Causes(error).ToArray();
        if (causes.Any(cause => cause is BadImageFormatException))
            return new("A bundled component is incompatible with this processor or operating system.", Reextract);

        var native = causes.Any(cause => cause is DllNotFoundException or EntryPointNotFoundException);
        if (native)
        {
            var system = platform switch
            {
                StartupPlatform.Windows => "If Windows names a VCRUNTIME or MSVCP DLL, install the Microsoft Visual C++ x64 Redistributable linked in the release README.",
                StartupPlatform.Linux => "Use a glibc Linux desktop with X11 or XWayland and install your distribution's .NET OS libraries, X11, Fontconfig, and a font. See the release README for package names.",
                StartupPlatform.MacOS => "Use a supported Apple Silicon macOS version. Check the macOS requirements and Gatekeeper instructions in the release README.",
                _ => "Check the OS requirements in the release README."
            };
            return new("A native component could not be loaded.", system + " " + Reextract);
        }

        if (causes.Any(cause => cause is RunspaceStartupException))
            return new("The embedded PowerShell runspace could not be initialized.",
                Reextract + " A separately installed pwsh will not repair the embedded engine.");

        if (causes.Any(cause => cause is FileNotFoundException or FileLoadException or TypeLoadException or MissingMethodException))
            return new("A bundled app component is missing or incompatible.", Reextract);

        if (platform == StartupPlatform.Linux &&
            causes.Any(cause => cause.Message.Contains("XOpenDisplay", StringComparison.OrdinalIgnoreCase) ||
                cause.Message.Contains("Failed to open X11", StringComparison.OrdinalIgnoreCase)))
            return new("The app could not connect to the X11 display.",
                "Open it inside an X11 or XWayland desktop session. See the release README for Linux prerequisites.");

        return new("The desktop app could not be initialized.",
            Reextract + " If a fresh copy has the same problem, run it from a terminal and include the startup error when reporting the issue.");
    }

    internal static void Report(Exception error, StartupFailure message, bool showDialog)
    {
        var text = $"{message.Headline}\n\n{message.Guidance}";
        try { Console.Error.WriteLine($"{ProductTitle}: {text}\n\nStartup details: {error}"); }
        catch (IOException) { }
        if (!showDialog || Environment.GetEnvironmentVariable("PSA_STARTUP_NO_DIALOG") == "1") return;
        try
        {
            switch (CurrentPlatform)
            {
                case StartupPlatform.Windows:
                    MessageBoxW(IntPtr.Zero, text, ProductTitle, 0x10);
                    break;
                case StartupPlatform.MacOS:
                    // The OS alert works even when the Avalonia desktop backend could not load.
                    StartAlert("/usr/bin/osascript", "-e", "on run argv", "-e",
                        "display alert \"PowerShell Analyzer 2026 could not start\" message (item 1 of argv) as critical",
                        "-e", "end run", text);
                    break;
                case StartupPlatform.Linux when !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")):
                    if (!StartAlert("zenity", "--error", "--title", ProductTitle, "--text", text))
                        StartAlert("kdialog", "--title", ProductTitle, "--error", text);
                    break;
            }
        }
        catch (Exception failure) when (failure is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException or Win32Exception)
        {
            // Stderr is the fallback when no native message box is available.
        }
    }

    private static bool StartAlert(string executable, params string[] arguments)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(info);
            return process is not null;
        }
        catch (Win32Exception) { return false; }
    }

    private static IEnumerable<Exception> Causes(Exception error)
    {
        for (var depth = 0; error is not null && depth < 12; depth++, error = error.InnerException!)
            yield return error;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(IntPtr window, string text, string caption, uint type);
}
