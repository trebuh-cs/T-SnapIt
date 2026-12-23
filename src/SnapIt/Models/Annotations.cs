using System.Drawing.Drawing2D;

namespace SnapIt.Models;

public abstract class AnnotationItem
{
    public Color Color { get; set; }
    public float StrokeWidth { get; set; }

    protected AnnotationItem(Color color, float strokeWidth)
    {
        Color = color;
        StrokeWidth = strokeWidth;
    }

    public abstract void Draw(Graphics g, Point offset);
    public abstract Rectangle GetBounds();
}

public sealed class PenAnnotation : AnnotationItem
{
    private int _minX, _minY, _maxX, _maxY;
    public List<Point> Points { get; } = new();

    public PenAnnotation(Color color, float strokeWidth, Point start)
        : base(color, strokeWidth)
    {
        Points.Add(start);
        _minX = _maxX = start.X;
        _minY = _maxY = start.Y;
    }

    public void AddPoint(Point p)
    {
        if (Points.Count > 0 && Points[^1] == p) return;
        Points.Add(p);
        if (p.X < _minX) _minX = p.X;
        if (p.X > _maxX) _maxX = p.X;
        if (p.Y < _minY) _minY = p.Y;
        if (p.Y > _maxY) _maxY = p.Y;
    }

    public override Rectangle GetBounds()
    {
        int pad = (int)MathF.Ceiling(StrokeWidth) + 4;
        return new Rectangle(_minX - pad, _minY - pad, (_maxX - _minX) + pad * 2, (_maxY - _minY) + pad * 2);
    }

    public override void Draw(Graphics g, Point offset)
    {
        if (Points.Count == 0) return;

        if (Points.Count == 1)
        {
            using var brush = new SolidBrush(Color);
            float r = StrokeWidth / 2f;
            g.FillEllipse(brush, Points[0].X - offset.X - r, Points[0].Y - offset.Y - r, StrokeWidth, StrokeWidth);
            return;
        }

        using var path = new GraphicsPath();
        var shifted = new PointF[Points.Count];
        for (int i = 0; i < Points.Count; i++)
        {
            shifted[i] = new PointF(Points[i].X - offset.X, Points[i].Y - offset.Y);
        }
        path.AddLines(shifted);

        using var pen = new Pen(Color, StrokeWidth)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        g.DrawPath(pen, path);
    }
}

public sealed class HighlighterAnnotation : AnnotationItem
{
    private int _minX, _minY, _maxX, _maxY;
    public List<Point> Points { get; } = new();

    public HighlighterAnnotation(Color color, float strokeWidth, Point start)
        : base(color, strokeWidth)
    {
        Points.Add(start);
        _minX = _maxX = start.X;
        _minY = _maxY = start.Y;
    }

    public void AddPoint(Point p)
    {
        if (Points.Count > 0 && Points[^1] == p) return;
        Points.Add(p);
        if (p.X < _minX) _minX = p.X;
        if (p.X > _maxX) _maxX = p.X;
        if (p.Y < _minY) _minY = p.Y;
        if (p.Y > _maxY) _maxY = p.Y;
    }

    public float EffectiveWidth => Math.Max(14f, StrokeWidth * 4.5f);

    public override Rectangle GetBounds()
    {
        int pad = (int)MathF.Ceiling(EffectiveWidth) + 4;
        return new Rectangle(_minX - pad, _minY - pad, (_maxX - _minX) + pad * 2, (_maxY - _minY) + pad * 2);
    }

    public override void Draw(Graphics g, Point offset)
    {
        if (Points.Count == 0) return;

        float width = EffectiveWidth;
        Color translucent = Color.FromArgb(100, Color.R, Color.G, Color.B);

        if (Points.Count == 1)
        {
            using var brush = new SolidBrush(translucent);
            float r = width / 2f;
            g.FillEllipse(brush, Points[0].X - offset.X - r, Points[0].Y - offset.Y - r, width, width);
            return;
        }

        using var path = new GraphicsPath();
        var shifted = new PointF[Points.Count];
        for (int i = 0; i < Points.Count; i++)
        {
            shifted[i] = new PointF(Points[i].X - offset.X, Points[i].Y - offset.Y);
        }
        path.AddLines(shifted);

        using var pen = new Pen(translucent, width)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        g.DrawPath(pen, path);
    }
}

public sealed class LineAnnotation : AnnotationItem
{
    public Point Start { get; set; }
    public Point End { get; set; }

    public LineAnnotation(Color color, float strokeWidth, Point start)
        : base(color, strokeWidth)
    {
        Start = start;
        End = start;
    }

    public override Rectangle GetBounds()
    {
        int pad = (int)MathF.Ceiling(StrokeWidth) + 4;
        int x = Math.Min(Start.X, End.X) - pad;
        int y = Math.Min(Start.Y, End.Y) - pad;
        int w = Math.Abs(End.X - Start.X) + pad * 2;
        int h = Math.Abs(End.Y - Start.Y) + pad * 2;
        return new Rectangle(x, y, w, h);
    }

    public override void Draw(Graphics g, Point offset)
    {
        using var pen = new Pen(Color, StrokeWidth)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };
        g.DrawLine(pen, Start.X - offset.X, Start.Y - offset.Y, End.X - offset.X, End.Y - offset.Y);
    }
}

public sealed class ArrowAnnotation : AnnotationItem
{
    public Point Start { get; set; }
    public Point End { get; set; }

    public ArrowAnnotation(Color color, float strokeWidth, Point start)
        : base(color, strokeWidth)
    {
        Start = start;
        End = start;
    }

    public override Rectangle GetBounds()
    {
        int pad = (int)MathF.Ceiling(Math.Clamp(StrokeWidth * 4.5f, 12f, 36f)) + 6;
        int x = Math.Min(Start.X, End.X) - pad;
        int y = Math.Min(Start.Y, End.Y) - pad;
        int w = Math.Abs(End.X - Start.X) + pad * 2;
        int h = Math.Abs(End.Y - Start.Y) + pad * 2;
        return new Rectangle(x, y, w, h);
    }

    public override void Draw(Graphics g, Point offset)
    {
        float x1 = Start.X - offset.X;
        float y1 = Start.Y - offset.Y;
        float x2 = End.X - offset.X;
        float y2 = End.Y - offset.Y;

        float dx = x2 - x1;
        float dy = y2 - y1;
        float length = MathF.Sqrt(dx * dx + dy * dy);
        if (length < 1f) return;

        float headLength = Math.Clamp(StrokeWidth * 4.5f, 12f, 36f);
        float headWidth = headLength * 0.65f;
        if (headLength > length * 0.75f)
        {
            headLength = length * 0.75f;
            headWidth = headLength * 0.65f;
        }

        float ux = dx / length;
        float uy = dy / length;

        float shaftEndX = x2 - ux * (headLength * 0.75f);
        float shaftEndY = y2 - uy * (headLength * 0.75f);

        using var pen = new Pen(Color, StrokeWidth)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Flat
        };
        g.DrawLine(pen, x1, y1, shaftEndX, shaftEndY);

        float baseCenterX = x2 - ux * headLength;
        float baseCenterY = y2 - uy * headLength;
        float perpX = -uy * (headWidth / 2f);
        float perpY = ux * (headWidth / 2f);

        PointF[] head =
        {
            new(x2, y2),
            new(baseCenterX + perpX, baseCenterY + perpY),
            new(baseCenterX + ux * (headLength * 0.18f), baseCenterY + uy * (headLength * 0.18f)),
            new(baseCenterX - perpX, baseCenterY - perpY)
        };

        using var brush = new SolidBrush(Color);
        g.FillPolygon(brush, head);
    }
}

public sealed class RectangleAnnotation : AnnotationItem
{
    public Point Start { get; set; }
    public Point End { get; set; }

    public RectangleAnnotation(Color color, float strokeWidth, Point start)
        : base(color, strokeWidth)
    {
        Start = start;
        End = start;
    }

    public override Rectangle GetBounds()
    {
        int pad = (int)MathF.Ceiling(StrokeWidth) + 4;
        int x = Math.Min(Start.X, End.X) - pad;
        int y = Math.Min(Start.Y, End.Y) - pad;
        int w = Math.Abs(End.X - Start.X) + pad * 2;
        int h = Math.Abs(End.Y - Start.Y) + pad * 2;
        return new Rectangle(x, y, w, h);
    }

    public override void Draw(Graphics g, Point offset)
    {
        int x = Math.Min(Start.X, End.X) - offset.X;
        int y = Math.Min(Start.Y, End.Y) - offset.Y;
        int w = Math.Abs(End.X - Start.X);
        int h = Math.Abs(End.Y - Start.Y);
        if (w <= 0 || h <= 0) return;

        using var pen = new Pen(Color, StrokeWidth)
        {
            LineJoin = LineJoin.Miter
        };
        g.DrawRectangle(pen, x, y, w, h);
    }
}

public sealed class TextAnnotation : AnnotationItem
{
    public Point Location { get; set; }
    public string Text { get; set; }
    public float FontSize { get; set; }
    private readonly Rectangle _cachedBounds;

    public TextAnnotation(Color color, float fontSize, Point location, string text)
        : base(color, 1f)
    {
        FontSize = fontSize;
        Location = location;
        Text = text;

        using var font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Point);
        Size sz = TextRenderer.MeasureText(text, font);
        _cachedBounds = new Rectangle(location.X - 4, location.Y - 4, sz.Width + 24, sz.Height + 16);
    }

    public override Rectangle GetBounds() => _cachedBounds;

    public override void Draw(Graphics g, Point offset)
    {
        if (string.IsNullOrWhiteSpace(Text)) return;

        using var font = new Font("Segoe UI", FontSize, FontStyle.Bold, GraphicsUnit.Point);
        float x = Location.X - offset.X;
        float y = Location.Y - offset.Y;

        using var shadowBrush = new SolidBrush(Color.FromArgb(140, 0, 0, 0));
        g.DrawString(Text, font, shadowBrush, x + 1.5f, y + 1.5f);

        using var brush = new SolidBrush(Color);
        g.DrawString(Text, font, brush, x, y);
    }
}
