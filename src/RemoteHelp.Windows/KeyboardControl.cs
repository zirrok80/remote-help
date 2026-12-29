using RemoteHelp.Core;
using System.Runtime.InteropServices;

namespace RemoteHelp.Windows;

public static class KeyboardControl
{
    // INPUT contains a union with the size and alignment of MOUSEINPUT (Windows x64).
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, Input[] events, int size);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    public static void Apply(RemoteInput input, nint controlWindow)
    {
        if (GetForegroundWindow() == controlWindow) return;
        var sequence = new List<Input>();
        void Add(ushort key, uint flags = 0, ushort scan = 0) =>
            sequence.Add(new Input { Type = 1, Key = key, Flags = flags, Scan = scan });

        if (input.Action == InputAction.Text && !char.IsControl((char)input.X))
        {
            Add(0, 4, input.X);
            Add(0, 6, input.X);
        }
        else if (input.Action == InputAction.Key && input.Y <= 3 &&
                 input.X is 8 or 9 or 13 or 27 or (>= 33 and <= 40) or 45 or 46
                     or (>= 48 and <= 57) or (>= 65 and <= 90) or (>= 112 and <= 123))
        {
            bool ctrl = (input.Y & 1) != 0, shift = (input.Y & 2) != 0;
            uint extended = input.X is >= 33 and <= 46 ? 1u : 0;
            if (ctrl) Add(17);
            if (shift) Add(16);
            Add(input.X, extended);
            Add(input.X, extended | 2);
            if (shift) Add(16, 2);
            if (ctrl) Add(17, 2);
        }
        else throw new InvalidDataException();

        // Submit down and up in one call so a disconnect cannot split a shortcut.
        var events = sequence.ToArray();
        int size = Marshal.SizeOf<Input>();
        uint sent = SendInput((uint)events.Length, events, size);
        if (sent == events.Length) return;
        if (sent > 0)
        {
            var releases = events.Skip((int)sent).Where(e => (e.Flags & 2) != 0).ToArray();
            SendInput((uint)releases.Length, releases, size);
        }
        throw new IOException("Windows hat die Tastatureingabe abgelehnt.");
    }
}
