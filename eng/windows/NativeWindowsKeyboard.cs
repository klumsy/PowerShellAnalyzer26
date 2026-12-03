using System;
using System.Runtime.InteropServices;
using System.Text;

namespace PowerShellAnalyzer.ReleaseVerification
{
    public static class NativeWindowsKeyboard
    {
        private const uint KeyboardInput = 1;
        private const uint Extended = 1;
        private const uint KeyUp = 2;
        private const uint Unicode = 4;
        private const uint ScanCode = 8;
        private const uint OwnerWindow = 4;
        private const uint ButtonClick = 0x00f5;

        [StructLayout(LayoutKind.Sequential)]
        private struct Keyboard
        {
            public ushort VirtualKey;
            public ushort Scan;
            public uint Flags;
            public uint Time;
            public UIntPtr Extra;
        }

        // INPUT is sized and aligned by its largest union member, even when sending only keys.
        [StructLayout(LayoutKind.Sequential)]
        private struct Mouse
        {
            public int X;
            public int Y;
            public uint Data;
            public uint Flags;
            public uint Time;
            public UIntPtr Extra;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public Keyboard Keyboard;
            [FieldOffset(0)] public Mouse Mouse;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Input
        {
            public uint Type;
            public InputUnion Data;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint count, [In] Input[] inputs, int size);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr window, uint relationship);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int virtualKey);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr window);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDlgItem(IntPtr dialog, int controlId);

        [DllImport("user32.dll")]
        private static extern bool IsChild(IntPtr parent, IntPtr child);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

        public static IntPtr UsePhysicalScreenCoordinates()
        {
            return SetThreadDpiAwarenessContext(new IntPtr(-4)); // Per-monitor-aware v2.
        }

        public static void RestoreScreenCoordinates(IntPtr context)
        {
            if (context != IntPtr.Zero)
                SetThreadDpiAwarenessContext(context);
        }

        public static int InputSize { get { return Marshal.SizeOf(typeof(Input)); } }

        public static bool IsForeground(IntPtr window, int process)
        {
            uint actualProcess;
            return window != IntPtr.Zero && GetForegroundWindow() == window &&
                GetWindowThreadProcessId(window, out actualProcess) != 0 && actualProcess == (uint)process;
        }

        public static bool TryActivate(IntPtr window, int process)
        {
            uint actualProcess;
            if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out actualProcess) == 0 ||
                actualProcess != (uint)process || !IsWindowEnabled(window))
                return false;
            if (!IsForeground(window, process))
                SetForegroundWindow(window);
            return IsForeground(window, process);
        }

        public static IntPtr FindForegroundOwnedWindow(IntPtr owner, int process)
        {
            var foreground = GetForegroundWindow();
            if (owner == IntPtr.Zero || foreground == owner || !IsForeground(foreground, process))
                return IntPtr.Zero;
            var current = foreground;
            for (var depth = 0; depth < 8 && current != IntPtr.Zero; depth++)
            {
                current = GetWindow(current, OwnerWindow);
                uint actualProcess;
                if (current == IntPtr.Zero || GetWindowThreadProcessId(current, out actualProcess) == 0 || actualProcess != (uint)process)
                    break;
                if (current == owner)
                    return foreground;
            }
            return IntPtr.Zero;
        }

        public static bool TryClickDialogButton(IntPtr dialog, int process, int controlId)
        {
            if (!IsForeground(dialog, process))
                return false;
            var button = GetDlgItem(dialog, controlId);
            var name = new StringBuilder(32);
            uint actualProcess;
            return button != IntPtr.Zero && IsChild(dialog, button) && IsWindowVisible(button) && IsWindowEnabled(button) &&
                GetWindowThreadProcessId(button, out actualProcess) != 0 && actualProcess == (uint)process &&
                GetClassName(button, name, name.Capacity) > 0 && String.Equals(name.ToString(), "Button", StringComparison.OrdinalIgnoreCase) &&
                IsForeground(dialog, process) && PostMessage(button, ButtonClick, IntPtr.Zero, IntPtr.Zero);
        }

        public static void Chord(IntPtr window, int process, ushort[] scanCodes, int repeat)
        {
            Dispatch(window, process, BuildChord(scanCodes, repeat));
        }

        private static Input[] BuildChord(ushort[] scanCodes, int repeat)
        {
            if (scanCodes == null || scanCodes.Length == 0 || scanCodes.Length > 4 || repeat < 1 || repeat > 512)
                throw new ArgumentException("Invalid keyboard replay chord.");
            var events = new Input[2 * repeat * scanCodes.Length];
            var position = 0;
            for (var r = 0; r < repeat; r++)
            {
                for (var i = 0; i < scanCodes.Length; i++)
                    events[position++] = Physical(scanCodes[i], false);
                for (var i = scanCodes.Length - 1; i >= 0; i--)
                    events[position++] = Physical(scanCodes[i], true);
            }
            return events;
        }

        public static void TypeText(IntPtr window, int process, string text)
        {
            if (String.IsNullOrEmpty(text) || text.Length > 512 || text.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                throw new ArgumentException("Replay text must be a single bounded line.");
            var events = new Input[2 * text.Length];
            for (var i = 0; i < text.Length; i++)
            {
                events[2 * i] = MakeInput(text[i], Unicode);
                events[2 * i + 1] = MakeInput(text[i], Unicode | KeyUp);
            }
            Dispatch(window, process, events);
        }

        private static Input Physical(ushort scan, bool release)
        {
            var flags = ScanCode | ((scan & 0xff00) == 0xe000 ? Extended : 0) | (release ? KeyUp : 0);
            return MakeInput((ushort)(scan & 0xff), flags);
        }

        private static Input MakeInput(ushort scan, uint flags)
        {
            return new Input { Type = KeyboardInput, Data = new InputUnion { Keyboard = new Keyboard { Scan = scan, Flags = flags } } };
        }

        private static void Dispatch(IntPtr window, int process, Input[] events)
        {
            foreach (var modifier in new[] { 0x10, 0x11, 0x12, 0x5b, 0x5c })
                if ((GetAsyncKeyState(modifier) & 0x8000) != 0)
                    throw new InvalidOperationException("An external modifier is held. Run on an idle dedicated test desktop.");
            if (!IsForeground(window, process))
                throw new InvalidOperationException("The published workbench lost the foreground; no keyboard input was sent.");
            var sent = SendInput((uint)events.Length, events, InputSize);
            if (sent != events.Length)
                throw new InvalidOperationException("Windows accepted " + sent + "/" + events.Length +
                    " keyboard events (Win32 error " + Marshal.GetLastWin32Error() + "). Check the interactive desktop and process integrity.");
        }
    }
}
