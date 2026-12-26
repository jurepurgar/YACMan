using System.Drawing.Drawing2D;
using YACMan.Core.ConnectionTree;

namespace YACMan.App;

internal sealed class TreeIcons : IDisposable
{
    private readonly List<Bitmap> bitmaps = [];
    public ImageList Images { get; }

    public static Color DefaultConnectedColor { get; } = Color.FromArgb(26, 137, 161);
    public static Color DefaultDisconnectedColor { get; } = Color.FromArgb(122, 135, 146);

    public TreeIcons(int dpi, int? connectedIconColorArgb = null, int? disconnectedIconColorArgb = null)
    {
        int size = Math.Clamp((int)Math.Round(16.0 * dpi / 96), 1, 256);
        Color connectedColor = ResolveColor(connectedIconColorArgb, DefaultConnectedColor);
        Color disconnectedColor = ResolveColor(disconnectedIconColorArgb, DefaultDisconnectedColor);
        Images = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(size, size) };
        Add("file", size, DrawFile);
        Add("unavailable", size, g => { DrawFile(g); DrawErrorBadge(g); });
        Add(GroupKey(null), size, g => DrawFolder(g, SystemColors.GrayText));
        foreach (GroupColor color in Enum.GetValues<GroupColor>())
        {
            Add(GroupKey(color), size, g => DrawFolder(g, GroupColorValue(color)));
        }
        foreach (ConnectionType type in Enum.GetValues<ConnectionType>())
        {
            Add(EntryKey(type, false), size, g => DrawEntry(g, type, false, connectedColor, disconnectedColor));
            Add(EntryKey(type, true), size, g => DrawEntry(g, type, true, connectedColor, disconnectedColor));
        }
    }

    public static Bitmap CreateEntryPreview(int dpi, ConnectionType type, bool connected, int? connectedIconColorArgb, int? disconnectedIconColorArgb)
    {
        int size = Math.Clamp((int)Math.Round(20.0 * dpi / 96), 1, 256);
        Color connectedColor = ResolveColor(connectedIconColorArgb, DefaultConnectedColor);
        Color disconnectedColor = ResolveColor(disconnectedIconColorArgb, DefaultDisconnectedColor);
        return CreateBitmap(size, graphics => DrawEntry(graphics, type, connected, connectedColor, disconnectedColor));
    }

    public static string GroupKey(GroupColor? color) => $"group-{color?.ToString() ?? "default"}";
    public static string EntryKey(ConnectionType type, bool connected) =>
        $"{type}-{(connected ? "connected" : "disconnected")}";

    public static Color GroupColorValue(GroupColor color) => color switch
    {
        GroupColor.Red => Color.FromArgb(190, 48, 48),
        GroupColor.Orange => Color.FromArgb(190, 93, 12),
        GroupColor.Yellow => Color.FromArgb(152, 116, 0),
        GroupColor.Green => Color.FromArgb(38, 133, 71),
        GroupColor.Blue => Color.FromArgb(35, 101, 190),
        GroupColor.Purple => Color.FromArgb(125, 68, 165),
        GroupColor.Teal => Color.FromArgb(0, 121, 112),
        GroupColor.Cyan => Color.FromArgb(0, 141, 174),
        GroupColor.Pink => Color.FromArgb(200, 61, 127),
        GroupColor.Brown => Color.FromArgb(139, 87, 55),
        GroupColor.Olive => Color.FromArgb(107, 124, 32),
        GroupColor.Indigo => Color.FromArgb(75, 76, 158),
        _ => throw new ArgumentOutOfRangeException(nameof(color))
    };

    private void Add(string key, int size, Action<Graphics> draw)
    {
        Bitmap bitmap = CreateBitmap(size, draw);
        bitmaps.Add(bitmap);
        Images.Images.Add(key, bitmap);
    }

    private static Bitmap CreateBitmap(int size, Action<Graphics> draw)
    {
        Bitmap bitmap = new(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.ScaleTransform(size / 16f, size / 16f);
            draw(graphics);
        }
        return bitmap;
    }

    private static Color ResolveColor(int? colorArgb, Color defaultColor) =>
        colorArgb is { } argb ? Color.FromArgb(argb) : defaultColor;

    private static void DrawFile(Graphics g)
    {
        PointF[] page = [new(3, 1.5f), new(9.5f, 1.5f), new(13, 5), new(13, 14.5f), new(3, 14.5f)];
        using SolidBrush fill = new(SystemColors.Window);
        using Pen outline = new(SystemColors.WindowText, 1) { LineJoin = LineJoin.Round };
        using Pen detail = new(SystemColors.GrayText, 0.9f);
        g.FillPolygon(fill, page);
        g.DrawPolygon(outline, page);
        g.DrawLines(outline, [new PointF(9.5f, 1.5f), new PointF(9.5f, 5), new PointF(13, 5)]);
        g.DrawLine(detail, 5, 7.5f, 11, 7.5f);
        g.DrawLine(detail, 5, 10, 11, 10);
        g.DrawLine(detail, 5, 12.5f, 9, 12.5f);
    }

    private static void DrawFolder(Graphics g, Color color)
    {
        PointF[] folder = [new(1.5f, 3), new(6.2f, 3), new(7.5f, 4.5f), new(14.5f, 4.5f), new(14.5f, 13), new(1.5f, 13)];
        using SolidBrush back = new(ControlPaint.Dark(color));
        using LinearGradientBrush front = new(new RectangleF(1.5f, 5.5f, 13, 7.5f), ControlPaint.Light(color), color, LinearGradientMode.Vertical);
        using Pen outline = new(ControlPaint.Dark(color, 0.4f), 1) { LineJoin = LineJoin.Round };
        g.FillPolygon(back, folder);
        g.FillRectangle(front, 1.5f, 5.5f, 13, 7.5f);
        g.DrawPolygon(outline, folder);
        using Pen seam = new(ControlPaint.Light(color, 0.4f), 0.8f);
        g.DrawLine(seam, 2.2f, 6, 13.8f, 6);
    }

    private static void DrawEntry(Graphics g, ConnectionType type, bool connected, Color connectedColor, Color disconnectedColor)
    {
        if (type is not (ConnectionType.Rdp or ConnectionType.Ssh))
        {
            throw new ArgumentOutOfRangeException(nameof(type));
        }

        Color frameColor = SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(65, 75, 85);
        Color screenColor = SystemInformation.HighContrast ? SystemColors.Window :
            connected ? connectedColor : disconnectedColor;
        using SolidBrush frame = new(frameColor);
        using LinearGradientBrush screen = new(new RectangleF(2.5f, 3, 11, 7), ControlPaint.Light(screenColor, 0.35f), screenColor, LinearGradientMode.Vertical);
        g.FillRectangle(frame, 1, 1.5f, 14, 10);
        g.FillRectangle(screen, 2.2f, 2.7f, 11.6f, 7.2f);
        g.FillRectangle(frame, 7, 11.5f, 2, 1.5f);
        g.FillRectangle(frame, 4.5f, 13, 7, 1);
        if (type == ConnectionType.Ssh)
        {
            using Pen prompt = new(SystemInformation.HighContrast ? SystemColors.WindowText : Color.White, 1.1f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLines(prompt, [new PointF(4, 4.4f), new PointF(5.8f, 6.1f), new PointF(4, 7.7f)]);
            g.DrawLine(prompt, 7.2f, 7.7f, 10.5f, 7.7f);
        }
    }

    private static void DrawErrorBadge(Graphics g)
    {
        using SolidBrush background = new(SystemColors.Window);
        using SolidBrush fill = new(Color.FromArgb(190, 48, 48));
        g.FillEllipse(background, 9, 9, 7, 7);
        g.FillEllipse(fill, 10, 10, 5, 5);
        using Pen mark = new(Color.White, 0.9f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(mark, 12.5f, 10.8f, 12.5f, 13.2f);
        g.DrawLine(mark, 12.5f, 14, 12.5f, 14.1f);
    }

    public void Dispose()
    {
        Images.Dispose();
        foreach (Bitmap bitmap in bitmaps)
        {
            bitmap.Dispose();
        }
    }
}
