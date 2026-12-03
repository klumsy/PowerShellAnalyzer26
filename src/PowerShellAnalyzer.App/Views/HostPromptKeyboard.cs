using Avalonia.Input;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

internal static class HostPromptKeyboard
{
    internal static bool IsModifier(Key key) => key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or
        Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin;

    internal static HostKeyState ReadState(KeyEventArgs e, IReadOnlySet<Key> heldModifiers)
    {
        var state = IsEnhanced(e) ? HostKeyState.EnhancedKey : HostKeyState.None;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) state |= HostKeyState.Shift;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            var right = heldModifiers.Contains(Key.RightCtrl);
            if (right) state |= HostKeyState.RightCtrl;
            if (!right || heldModifiers.Contains(Key.LeftCtrl)) state |= HostKeyState.LeftCtrl;
        }
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            var right = heldModifiers.Contains(Key.RightAlt);
            if (right) state |= HostKeyState.RightAlt;
            if (!right || heldModifiers.Contains(Key.LeftAlt)) state |= HostKeyState.LeftAlt;
        }
        return state;
    }

    internal static HostPromptResponse.Key? TranslateDown(KeyEventArgs e, IReadOnlySet<Key> heldModifiers)
    {
        var keyCode = GetVirtualKey(e.Key);
        var character = GetCharacter(e);
        return keyCode == 0 && character == '\0' ? null : new(keyCode, character, ReadState(e, heldModifiers), KeyDown: true);
    }

    private static char GetCharacter(KeyEventArgs e)
    {
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) == KeyModifiers.Control &&
            e.Key is >= Key.A and <= Key.Z)
            return (char)(1 + e.Key - Key.A);
        return e.Key switch
        {
            Key.Back => '\b', Key.Tab => '\t', Key.Enter => '\r', Key.Escape => '\u001b',
            _ when e.KeySymbol is [var symbol] && !char.IsSurrogate(symbol) => symbol,
            Key.Space when e.KeySymbol is null => ' ',
            _ => '\0'
        };
    }

    private static bool IsEnhanced(KeyEventArgs e) => e.PhysicalKey is PhysicalKey.NumPadEnter or PhysicalKey.NumPadDivide ||
        e.PhysicalKey is not (>= PhysicalKey.NumPad0 and <= PhysicalKey.NumPad9) &&
        e.Key is Key.Left or Key.Up or Key.Right or Key.Down or Key.Insert or Key.Delete or Key.Home or Key.End or Key.PageUp or Key.PageDown;

    // KeyInfo uses virtual-key codes, which are not the ordinal values of Avalonia's Key enum.
    private static int GetVirtualKey(Key key) => key switch
    {
        >= Key.A and <= Key.Z => 0x41 + (key - Key.A),
        >= Key.D0 and <= Key.D9 => 0x30 + (key - Key.D0),
        >= Key.NumPad0 and <= Key.NumPad9 => 0x60 + (key - Key.NumPad0),
        >= Key.F1 and <= Key.F24 => 0x70 + (key - Key.F1),
        Key.Cancel => 0x03, Key.Back => 0x08, Key.Tab => 0x09, Key.Clear => 0x0C, Key.Enter => 0x0D,
        Key.Pause => 0x13, Key.CapsLock => 0x14, Key.Escape => 0x1B, Key.Space => 0x20,
        Key.PageUp => 0x21, Key.PageDown => 0x22, Key.End => 0x23, Key.Home => 0x24,
        Key.Left => 0x25, Key.Up => 0x26, Key.Right => 0x27, Key.Down => 0x28,
        Key.PrintScreen => 0x2C, Key.Insert => 0x2D, Key.Delete => 0x2E, Key.Help => 0x2F, Key.Apps => 0x5D,
        Key.Multiply => 0x6A, Key.Add => 0x6B, Key.Separator => 0x6C, Key.Subtract => 0x6D,
        Key.Decimal => 0x6E, Key.Divide => 0x6F, Key.NumLock => 0x90, Key.Scroll => 0x91,
        Key.OemSemicolon => 0xBA, Key.OemPlus => 0xBB, Key.OemComma => 0xBC, Key.OemMinus => 0xBD,
        Key.OemPeriod => 0xBE, Key.OemQuestion => 0xBF, Key.OemTilde => 0xC0,
        Key.OemOpenBrackets => 0xDB, Key.OemPipe => 0xDC, Key.OemCloseBrackets => 0xDD,
        Key.OemQuotes => 0xDE, Key.Oem8 => 0xDF, Key.OemBackslash => 0xE2,
        _ => 0
    };
}
