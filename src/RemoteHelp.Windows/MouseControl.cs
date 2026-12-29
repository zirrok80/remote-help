using RemoteHelp.Core;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RemoteHelp.Windows;

public sealed class MouseControl : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public MouseData Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseData
    {
        public int X, Y, Data;
        public uint Flags, Time;
        public nuint Extra;
    }

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, Input[] events, int size);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(System.Drawing.Point point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    private bool left, right;
    private readonly System.Drawing.Rectangle bounds = Screen.PrimaryScreen!.Bounds;

    public void Apply(RemoteInput e, nint controlWindow)
    {
        if (bounds != Screen.PrimaryScreen!.Bounds)
            throw new IOException("Anzeige ge�ndert.");
        int x = e.X * bounds.Width / 65536, y = e.Y * bounds.Height / 65536;
        const uint rootWindow = 2;
        var target = WindowFromPoint(new System.Drawing.Point(x, y));
        if (e.Action == InputAction.Release || GetAncestor(target, rootWindow) == controlWindow)
        {
            Dispose();
            return;
        }
        if ((e.Action == InputAction.LeftUp && !left) || (e.Action == InputAction.RightUp && !right)) return;
        uint flag = e.Action switch
        {
            InputAction.Move => 0,
            InputAction.LeftDown when !left => 2,
            InputAction.LeftUp when left => 4,
            InputAction.RightDown when !right => 8,
            InputAction.RightUp when right => 16,
            InputAction.Wheel when Math.Abs((int)e.Delta) <= 1200 => 2048,
            _ => throw new InvalidDataException()
        };
        var input = new Input { Mouse = new MouseData {
            X = e.X, Y = e.Y, Flags = 0x8001 | flag, Data = flag == 2048 ? e.Delta : 0
        }};
        if (SendInput(1, [input], Marshal.SizeOf<Input>()) != 1)
            throw new IOException("Windows hat die Eingabe abgelehnt.");
        if (flag is 2 or 4) left = flag == 2;
        if (flag is 8 or 16) right = flag == 8;
    }

    public void Dispose()
    {
        uint flags = (left ? 4u : 0) | (right ? 16u : 0);
        if (flags != 0 && SendInput(1, [new Input { Mouse = new MouseData { Flags = flags } }], Marshal.SizeOf<Input>()) == 1)
            left = right = false;
    }
}


