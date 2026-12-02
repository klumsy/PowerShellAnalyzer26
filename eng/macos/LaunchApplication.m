#import <AppKit/AppKit.h>
#include <errno.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <unistd.h>

static int failure(NSString *reason, BOOL checkOnly)
{
    NSString *message = [reason stringByAppendingString:
        @"\n\nThe release includes .NET and PowerShell. Download the Apple Silicon ZIP again, "
        "extract the whole archive, and open the app from the extracted folder."];
    fprintf(stderr, "PowerShell Analyzer 2026 could not start.\n%s\n", message.UTF8String);
    const char *quiet = getenv("PSA_STARTUP_NO_DIALOG");
    if (!checkOnly && (quiet == NULL || strcmp(quiet, "1") != 0)) {
        [NSApplication sharedApplication];
        [NSApp setActivationPolicy:NSApplicationActivationPolicyAccessory];
        NSAlert *alert = [[NSAlert alloc] init];
        alert.alertStyle = NSAlertStyleCritical;
        alert.messageText = @"PowerShell Analyzer 2026 could not start";
        alert.informativeText = message;
        [alert addButtonWithTitle:@"OK"];
        [alert runModal];
    }
    return 78;
}

int main(int argc, char **argv)
{
    @autoreleasepool {
        BOOL checkOnly = argc == 2 && strcmp(argv[1], "--check-install") == 0;
        BOOL diagnostic = checkOnly || (argc == 2 && strcmp(argv[1], "--check-runtime") == 0);
#if !defined(__arm64__)
        return failure(@"This package requires an Apple Silicon Mac. It does not run on Intel Macs or in Rosetta mode.", diagnostic);
#endif
        NSString *launcher = NSBundle.mainBundle.executablePath;
        NSString *folder = launcher.stringByDeletingLastPathComponent;
        if (!folder) return failure(@"Could not find the app bundle's launch directory.", diagnostic);

        NSArray<NSString *> *required = @[
            @"PowerShellAnalyzer.App", @"PowerShellAnalyzer.App.dll", @"PowerShellAnalyzer.App.deps.json",
            @"PowerShellAnalyzer.App.runtimeconfig.json", @"Avalonia.Base.dll",
            @"libhostfxr.dylib", @"libhostpolicy.dylib", @"libcoreclr.dylib", @"libSystem.Native.dylib",
            @"System.Private.CoreLib.dll", @"System.Runtime.dll", @"System.Console.dll",
            @"System.Management.Automation.dll", @"libpsl-native.dylib",
            @"Microsoft.PowerShell.Commands.Management.dll", @"Microsoft.PowerShell.Commands.Utility.dll",
            @"Modules/Microsoft.PowerShell.Management/Microsoft.PowerShell.Management.psd1",
            @"Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1"
        ];
        for (NSString *relative in required) {
            const char *path = [folder stringByAppendingPathComponent:relative].fileSystemRepresentation;
            struct stat file;
            if (stat(path, &file) != 0 || !S_ISREG(file.st_mode) || access(path, R_OK) != 0)
                return failure([NSString stringWithFormat:@"Missing or unreadable bundled file: %@", relative], diagnostic);
        }
        NSString *app = [folder stringByAppendingPathComponent:@"PowerShellAnalyzer.App"];
        if (access(app.fileSystemRepresentation, X_OK) != 0)
            return failure(@"The bundled app has lost its executable permission.", diagnostic);
        if (checkOnly) {
            puts("PowerShell Analyzer 2026: bundled startup files found.");
            return 0;
        }
        argv[0] = (char *)app.fileSystemRepresentation;
        execv(argv[0], argv);
        return failure([NSString stringWithFormat:@"macOS could not open the bundled app: %s", strerror(errno)], diagnostic);
    }
}
