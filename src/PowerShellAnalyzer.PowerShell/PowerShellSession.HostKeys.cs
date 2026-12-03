using System.Management.Automation.Host;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private KeyInfo ReadHostKey(ReadKeyOptions options)
    {
        const ReadKeyOptions directions = ReadKeyOptions.IncludeKeyDown | ReadKeyOptions.IncludeKeyUp;
        const ReadKeyOptions known = directions | ReadKeyOptions.NoEcho | ReadKeyOptions.AllowCtrlC;
        if ((options & directions) == 0 || (options & ~known) != 0)
            throw new ArgumentException("ReadKey requires IncludeKeyDown, IncludeKeyUp, or both.", nameof(options));

        var input = new HostRawKeyInput(options.HasFlag(ReadKeyOptions.IncludeKeyDown), options.HasFlag(ReadKeyOptions.IncludeKeyUp),
            options.HasFlag(ReadKeyOptions.NoEcho), options.HasFlag(ReadKeyOptions.AllowCtrlC));
        var key = (HostPromptResponse.Key)WaitForHostReply(HostPromptKind.RawKey, "PowerShell is waiting for a key",
            input.IncludeKeyDown ? "Press a key to continue." : "Press and release a key to continue.", rawKey: input);
        if (!input.NoEcho)
        {
            if (key.Character == '\r') WriteHostText(string.Empty, appendNewLine: true);
            else if (!char.IsControl(key.Character)) WriteHostText(key.Character.ToString(), appendNewLine: false);
        }
        return new KeyInfo(key.VirtualKeyCode, key.Character, (ControlKeyStates)key.State, key.KeyDown);
    }

    private static bool MatchesRawKey(HostRawKeyInput input, HostPromptResponse.Key key)
    {
        const HostKeyState known = HostKeyState.LeftCtrl | HostKeyState.RightCtrl | HostKeyState.LeftAlt |
            HostKeyState.RightAlt | HostKeyState.Shift | HostKeyState.EnhancedKey;
        return (key.KeyDown ? input.IncludeKeyDown : input.IncludeKeyUp) && (key.State & ~known) == 0 &&
            key.VirtualKeyCode is >= 0 and <= 255 && !char.IsSurrogate(key.Character) &&
            (key.VirtualKeyCode != 0 || key.Character != '\0') && (input.AllowCtrlC || !key.IsControlC && key.Character != '\u0003');
    }
}
