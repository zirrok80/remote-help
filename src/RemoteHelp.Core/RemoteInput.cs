namespace RemoteHelp.Core;

public enum InputAction : byte { Move, LeftDown, LeftUp, RightDown, RightUp, Wheel, Release, Text, Key, Copy }
[Flags]
public enum Permission : byte { View = 0, Mouse = 1, Keyboard = 2 }

public readonly record struct RemoteInput(InputAction Action, ushort X, ushort Y, short Delta = 0)
{
    public static RemoteInput? Map(InputAction action, double x, double y, double width, double height,
        int pixelsWide, int pixelsHigh, int delta = 0)
    {
        double scale = Math.Min(width / pixelsWide, height / pixelsHigh);
        double w = pixelsWide * scale, h = pixelsHigh * scale;
        x -= (width - w) / 2;
        y -= (height - h) / 2;
        if (x < 0 || y < 0 || x >= w || y >= h) return null;
        return new(action, (ushort)(x / w * 65535), (ushort)(y / h * 65535), (short)Math.Clamp(delta, -1200, 1200));
    }
}


