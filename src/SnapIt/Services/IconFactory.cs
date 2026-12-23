using System.Drawing.Drawing2D;
using SnapIt.Native;

namespace SnapIt.Services;

public static class IconFactory
{
    public static Icon CreateAppIcon(int size = 32)
    {
        using var bmp = CreateLogoBitmap(size);
        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            Win32.DestroyIcon(hIcon);
        }
    }

    public static Bitmap CreateLogoBitmap(int size)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);

        float pad = size * 0.06f;
        float r = size * 0.24f;
        var bgRect = new RectangleF(pad, pad, size - pad * 2, size - pad * 2);

        using (var path = CreateRoundedRect(bgRect, r))
        using (var bgBrush = new LinearGradientBrush(bgRect, Color.FromArgb(30, 41, 59), Color.FromArgb(15, 23, 42), 45f))
        {
            g.FillPath(bgBrush, path);
        }

        // Viewfinder corner brackets in vibrant sky-cyan
        float m = size * 0.24f;
        float cornerLen = size * 0.18f;
        float left = m;
        float top = m;
        float right = size - m;
        float bottom = size - m;

        using var bracketPen = new Pen(Color.FromArgb(56, 189, 248), Math.Max(2f, size * 0.09f))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };

        // Top-left
        g.DrawLines(bracketPen, new[] { new PointF(left, top + cornerLen), new PointF(left, top), new PointF(left + cornerLen, top) });
        // Top-right
        g.DrawLines(bracketPen, new[] { new PointF(right - cornerLen, top), new PointF(right, top), new PointF(right, top + cornerLen) });
        // Bottom-left
        g.DrawLines(bracketPen, new[] { new PointF(left, bottom - cornerLen), new PointF(left, bottom), new PointF(left + cornerLen, bottom) });
        // Bottom-right
        g.DrawLines(bracketPen, new[] { new PointF(right - cornerLen, bottom), new PointF(right, bottom), new PointF(right, bottom - cornerLen) });

        // Center capture dot
        float dot = size * 0.18f;
        using var dotBrush = new SolidBrush(Color.White);
        g.FillEllipse(dotBrush, (size - dot) / 2f, (size - dot) / 2f, dot, dot);

        return bmp;
    }

    public static GraphicsPath CreateRoundedRect(RectangleF rect, float radius)
    {
        float d = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
        var path = new GraphicsPath();
        if (d <= 0.1f)
        {
            path.AddRectangle(rect);
            return path;
        }

        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
