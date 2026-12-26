using System.Drawing;
using System.Drawing.Drawing2D;

namespace Paddock.App.Helpers;

/// <summary>
/// Colourful round glyphs for the tray menu, drawn at runtime so they stay sharp
/// at any DPI without shipping image files. Glyphs are designed on a 16-unit grid
/// and scaled to <paramref name="size"/> pixels.
/// </summary>
internal static class TrayMenuIcons
{
    private static readonly Color Red = Color.FromArgb(255, 69, 58);
    private static readonly Color Blue = Color.FromArgb(10, 132, 255);
    private static readonly Color Green = Color.FromArgb(48, 209, 88);
    private static readonly Color Gray = Color.FromArgb(142, 142, 147);
    private static readonly Color Violet = Color.FromArgb(175, 82, 222);
    private static readonly Color Teal = Color.FromArgb(48, 176, 199);
    private static readonly Color Amber = Color.FromArgb(255, 159, 10);
    private static readonly Color Indigo = Color.FromArgb(94, 92, 230);

    /// <summary>Menu icon edge in device pixels for the current system DPI.</summary>
    public static int CurrentSize()
    {
        using var g = Graphics.FromHwnd(IntPtr.Zero);
        return (int)Math.Round(16 * g.DpiX / 96f);
    }

    public static Bitmap NewPad(int size) => Draw(size, Red, g =>
    {
        using var pen = WhitePen(2f);
        g.DrawLine(pen, 8f, 4.5f, 8f, 11.5f);
        g.DrawLine(pen, 4.5f, 8f, 11.5f, 8f);
    });

    public static Bitmap AutoOrganize(int size) => Draw(size, Violet, g =>
    {
        // Four tiles, one of them a sparkle: "sorted for you".
        using var white = new SolidBrush(Color.White);
        g.FillRectangle(white, 4f, 4f, 3.4f, 3.4f);
        g.FillRectangle(white, 4f, 8.6f, 3.4f, 3.4f);
        g.FillRectangle(white, 8.6f, 8.6f, 3.4f, 3.4f);

        using var path = new GraphicsPath();
        path.AddPolygon(new PointF[]
        {
            new(10.3f, 3.2f), new(11f, 5f), new(12.8f, 5.7f), new(11f, 6.4f),
            new(10.3f, 8.2f), new(9.6f, 6.4f), new(7.8f, 5.7f), new(9.6f, 5f),
        });
        g.FillPath(white, path);
    });

    public static Bitmap Folder(int size) => Draw(size, Amber, g =>
    {
        using var pen = WhitePen(1.25f);
        g.DrawPolygon(pen, new PointF[] { new(3,4), new(7,4), new(8.5f,5.5f), new(13,5.5f), new(13,12), new(3,12) });
    });

    public static Bitmap Application(int size) => Draw(size, Green, g =>
    {
        using var pen = WhitePen(1.3f);
        g.DrawRectangle(pen, 3.5f,4,9,8);
        g.DrawLine(pen, 4,6.5f,12,6.5f);
    });

    public static Bitmap Config(int size) => Draw(size, Teal, g =>
    {
        // Three stacked layers: a saved layout.
        using var pen = WhitePen(1.5f);
        g.DrawLine(pen, 4.6f, 5.4f, 11.4f, 5.4f);
        g.DrawLine(pen, 4.6f, 8f, 11.4f, 8f);
        g.DrawLine(pen, 4.6f, 10.6f, 11.4f, 10.6f);
    });

    public static Bitmap ShowHidden(int size) => Draw(size, Amber, g =>
    {
        // An eye.
        using var pen = WhitePen(1.4f);
        using var white = new SolidBrush(Color.White);
        g.DrawArc(pen, 3.2f, 4.6f, 9.6f, 9.6f, 210, 120);
        g.DrawArc(pen, 3.2f, 1.8f, 9.6f, 9.6f, 30, 120);
        g.FillEllipse(white, 6.4f, 6.4f, 3.2f, 3.2f);
    });

    public static Bitmap PadStyle(int size) => Draw(size, Indigo, g =>
    {
        // Two overlapping panes, the front one translucent: style / glass.
        using var back = new SolidBrush(Color.FromArgb(150, 255, 255, 255));
        using var front = new SolidBrush(Color.White);
        g.FillRectangle(back, 4.2f, 4.2f, 5.6f, 5.6f);
        g.FillRectangle(front, 6.4f, 6.4f, 5.6f, 5.6f);
    });

    public static Bitmap ArrangePads(int size) => Draw(size, Violet, g =>
    {
        // A tidy 2×2 grid of tiles: rearranged, nothing added.
        using var white = new SolidBrush(Color.White);
        g.FillRectangle(white, 4f, 4f, 3.4f, 3.4f);
        g.FillRectangle(white, 8.6f, 4f, 3.4f, 3.4f);
        g.FillRectangle(white, 4f, 8.6f, 3.4f, 3.4f);
        g.FillRectangle(white, 8.6f, 8.6f, 3.4f, 3.4f);
    });

    public static Bitmap Settings(int size) => Draw(size, Blue, g =>
    {
        using var white = new SolidBrush(Color.White);
        using var hole = new SolidBrush(Blue);

        // Eight teeth around a solid hub, then punch the axle hole back out.
        for (int i = 0; i < 8; i++)
        {
            var state = g.Save();
            g.TranslateTransform(8f, 8f);
            g.RotateTransform(i * 45f);
            g.FillRectangle(white, -1.1f, -6f, 2.2f, 3f);
            g.Restore(state);
        }
        g.FillEllipse(white, 3.8f, 3.8f, 8.4f, 8.4f);
        g.FillEllipse(hole, 6.2f, 6.2f, 3.6f, 3.6f);
    });

    public static Bitmap About(int size) => Draw(size, Green, g =>
    {
        using var white = new SolidBrush(Color.White);
        using var pen = WhitePen(2f);
        g.FillEllipse(white, 6.9f, 3.4f, 2.2f, 2.2f);
        g.DrawLine(pen, 8f, 7.4f, 8f, 11.8f);
    });

    public static Bitmap Exit(int size) => Draw(size, Gray, g =>
    {
        // Power symbol: an arc open at the top with a stroke through the gap.
        using var pen = WhitePen(1.7f);
        g.DrawArc(pen, 4.2f, 4.6f, 7.6f, 7.6f, -50f, 280f);
        g.DrawLine(pen, 8f, 3.6f, 8f, 8f);
    });

    private static Pen WhitePen(float width) =>
        new(Color.White, width) { StartCap = LineCap.Round, EndCap = LineCap.Round };

    private static Bitmap Draw(int size, Color background, Action<Graphics> glyph)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);
        g.ScaleTransform(size / 16f, size / 16f);

        using (var bg = new SolidBrush(background))
            g.FillEllipse(bg, 0.5f, 0.5f, 15f, 15f);

        glyph(g);
        return bmp;
    }
}
