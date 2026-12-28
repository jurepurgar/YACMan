using System.Drawing;

namespace YACMan.Rdp;

internal static class RdpDesktopSize
{
    public static Size Initial(Size? displaySize, Size hostSize) =>
        Normalize(displaySize is { Width: > 0, Height: > 0 } size ? size : hostSize);

    public static Size Normalize(Size size)
    {
        // RDP display updates require an even width and dimensions between 200 and 8192.
        int width = Math.Clamp(size.Width, 200, 8192) & ~1;
        int height = Math.Clamp(size.Height, 200, 8192);
        return new Size(width, height);
    }
}
