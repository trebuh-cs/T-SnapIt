using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using SnapIt.Models;
using SnapIt.Native;
using SnapIt.Services;

namespace SnapIt.UI;

public sealed class CaptureOverlayForm : Form
{
    private enum InteractionMode
    {
        None,
        Selecting,
        MovingSelection,
        ResizingSelection,
        DrawingAnnotation
    }

    private enum ResizeHandle
    {
        None,
        TopLeft,
        Top,
        TopRight,
        Right,
        BottomRight,
        Bottom,
        BottomLeft,
        Left
    }

    private enum ToolbarButtonKind
    {
        ToolPen,
        ToolLine,
        ToolArrow,
        ToolRectangle,
        ToolHighlighter,
        ToolText,
        ColorPicker,
        Undo,
        ActionCopy,
        ActionSave,
        ActionClose
    }

    private sealed record ToolbarButton(ToolbarButtonKind Kind, Rectangle Bounds, string Tooltip);

    private static readonly Color[] PresetColors =
    {
        Color.FromArgb(239, 68, 68),   // Red
        Color.FromArgb(249, 115, 22),  // Orange
        Color.FromArgb(250, 204, 21),  // Yellow
        Color.FromArgb(34, 197, 94),   // Green
        Color.FromArgb(56, 189, 248),  // Sky Blue
        Color.FromArgb(59, 130, 246),  // Blue
        Color.FromArgb(168, 85, 247),  // Purple
        Color.FromArgb(236, 72, 153),  // Pink
        Color.FromArgb(255, 255, 255), // White
        Color.FromArgb(15, 23, 42)     // Dark Slate
    };

    private const string InitialHintText = "Select area  •  Ctrl+A full screen  •  Esc cancel";
    private const int HandleSize = 8;
    private const int HandleHitPadding = 5;
    private const int ToolbarButtonSize = 32;
    private const int ToolbarPadding = 4;
    private const int ToolbarGap = 6;

    private readonly ScreenSurface _surface;
    private readonly Rectangle _virtualBounds;
    private readonly AppSettings _settings;

    // Persistent native GDI backbuffer (avoids WinForms per-frame BufferedGraphics bitmap churn)
    private IntPtr _backDc;
    private IntPtr _backBitmap;
    private IntPtr _backOldObj;

    // Cached fonts (zero per-frame allocations)
    private readonly Font _hintFont = new("Segoe UI", 9.5f, FontStyle.Regular, GraphicsUnit.Point);
    private readonly Font _badgeFont = new("Segoe UI", 9f, FontStyle.Bold, GraphicsUnit.Point);
    private readonly Font _tooltipFont = new("Segoe UI", 8.5f, FontStyle.Regular, GraphicsUnit.Point);
    private readonly Font _hudFont = new("Segoe UI", 9.5f, FontStyle.Bold, GraphicsUnit.Point);
    private readonly Font _textGlyphFont = new("Segoe UI", 12f, FontStyle.Bold, GraphicsUnit.Point);
    private readonly Size _hintBoxSize;
    private readonly Size _maxBadgeSize;

    private readonly List<AnnotationItem> _annotations = new();
    private readonly Stack<AnnotationItem> _redoStack = new();

    private readonly List<ToolbarButton> _toolbarButtons = new();
    private readonly List<(Color Color, Rectangle Bounds)> _colorSwatches = new();
    private Rectangle _verticalToolbarRect;
    private Rectangle _horizontalToolbarRect;
    private Rectangle _colorPopupRect;
    private Rectangle _customColorButtonRect;

    private Rectangle _selection = Rectangle.Empty;
    private bool _hasSelection;
    private InteractionMode _mode = InteractionMode.None;
    private ResizeHandle _activeHandle = ResizeHandle.None;
    private Point _dragStart;
    private Rectangle _selectionAtDragStart;
    private Point _lastMousePos;

    // Dirty-region tracking rectangles
    private Rectangle _lastHintRect = Rectangle.Empty;
    private Rectangle _lastSelectionChromeRect = Rectangle.Empty;
    private Rectangle _lastTooltipRect = Rectangle.Empty;
    private Rectangle _lastHudRect = Rectangle.Empty;
    private Rectangle _lastCurrentAnnotationRect = Rectangle.Empty;

    private AnnotationTool _activeTool = AnnotationTool.None;
    private AnnotationItem? _currentAnnotation;
    private Color _activeColor;
    private float _strokeWidth;
    private float _fontSize;

    private ToolbarButtonKind? _hoveredButton;
    private bool _showColorPopup;

    private TextBox? _activeTextBox;
    private Point _textOrigin;

    private string? _hudMessage;
    private readonly System.Windows.Forms.Timer _hudTimer;
    private bool _showingDialog;

    public CaptureOverlayForm(ScreenSurface capture, AppSettings settings, Icon appIcon)
    {
        _surface = capture;
        _virtualBounds = capture.VirtualBounds;
        _settings = settings;

        _activeColor = settings.AnnotationColor;
        _strokeWidth = Math.Clamp(settings.StrokeWidth, 1f, 24f);
        _fontSize = Math.Clamp(settings.FontSize, 10f, 72f);

        Size measuredHint = TextRenderer.MeasureText(InitialHintText, _hintFont);
        _hintBoxSize = new Size(measuredHint.Width + 24, measuredHint.Height + 12);

        Size measuredBadge = TextRenderer.MeasureText("9999 × 9999", _badgeFont);
        _maxBadgeSize = new Size(measuredBadge.Width + 28, measuredBadge.Height + 14);

        InitBackBuffer(_virtualBounds.Width, _virtualBounds.Height);

        Icon = appIcon;
        Text = "SnapIt";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = _virtualBounds;
        TopMost = true;
        ShowInTaskbar = false;
        KeyPreview = true;
        DoubleBuffered = false; // We manage our own persistent native GDI backbuffer
        Cursor = Cursors.Cross;

        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.Opaque,
            true);

        _hudTimer = new System.Windows.Forms.Timer { Interval = 1100 };
        _hudTimer.Tick += (_, _) =>
        {
            _hudTimer.Stop();
            _hudMessage = null;
            InvalidateRect(_lastHudRect);
            _lastHudRect = Rectangle.Empty;
        };
    }

    private void InitBackBuffer(int width, int height)
    {
        IntPtr screenDc = Win32.GetDC(IntPtr.Zero);
        try
        {
            _backDc = Win32.CreateCompatibleDC(screenDc);
            _backBitmap = Win32.CreateCompatibleBitmap(screenDc, Math.Max(1, width), Math.Max(1, height));
            _backOldObj = Win32.SelectObject(_backDc, _backBitmap);
        }
        finally
        {
            if (screenDc != IntPtr.Zero)
            {
                Win32.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }
    }

    private void DisposeBackBuffer()
    {
        if (_backOldObj != IntPtr.Zero && _backDc != IntPtr.Zero)
        {
            Win32.SelectObject(_backDc, _backOldObj);
            _backOldObj = IntPtr.Zero;
        }
        if (_backBitmap != IntPtr.Zero)
        {
            Win32.DeleteObject(_backBitmap);
            _backBitmap = IntPtr.Zero;
        }
        if (_backDc != IntPtr.Zero)
        {
            Win32.DeleteDC(_backDc);
            _backDc = IntPtr.Zero;
        }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW (keeps out of Alt+Tab)
            return cp;
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Win32.SetWindowPos(
            Handle,
            Win32.HWND_TOPMOST,
            _virtualBounds.X,
            _virtualBounds.Y,
            _virtualBounds.Width,
            _virtualBounds.Height,
            Win32.SWP_SHOWWINDOW);

        Activate();
        Focus();
        _lastMousePos = PointToClient(Cursor.Position);
        Invalidate();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // Opaque custom paint handles the entire surface
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (_backDc == IntPtr.Zero) return;

        Rectangle clip = Rectangle.Intersect(e.ClipRectangle, new Rectangle(0, 0, Width, Height));
        if (clip.Width <= 0 || clip.Height <= 0) return;

        // 1. Native hardware-format BitBlt with zero overdraw (dimmed strips around selection + bright interior)
        bool hasValidSelection = _hasSelection && _selection.Width > 0 && _selection.Height > 0;
        if (!hasValidSelection)
        {
            Win32.BitBlt(
                _backDc, clip.X, clip.Y, clip.Width, clip.Height,
                _surface.DimmedDc, clip.X, clip.Y, Win32.SRCCOPY);
        }
        else
        {
            Rectangle bright = Rectangle.Intersect(clip, _selection);
            if (bright.Width <= 0 || bright.Height <= 0)
            {
                Win32.BitBlt(
                    _backDc, clip.X, clip.Y, clip.Width, clip.Height,
                    _surface.DimmedDc, clip.X, clip.Y, Win32.SRCCOPY);
            }
            else
            {
                // Bright interior
                Win32.BitBlt(
                    _backDc, bright.X, bright.Y, bright.Width, bright.Height,
                    _surface.BrightDc, bright.X, bright.Y, Win32.SRCCOPY);

                // Top dimmed strip
                int topH = bright.Top - clip.Top;
                if (topH > 0)
                {
                    Win32.BitBlt(_backDc, clip.Left, clip.Top, clip.Width, topH,
                        _surface.DimmedDc, clip.Left, clip.Top, Win32.SRCCOPY);
                }

                // Bottom dimmed strip
                int botH = clip.Bottom - bright.Bottom;
                if (botH > 0)
                {
                    Win32.BitBlt(_backDc, clip.Left, bright.Bottom, clip.Width, botH,
                        _surface.DimmedDc, clip.Left, bright.Bottom, Win32.SRCCOPY);
                }

                // Left dimmed strip
                int leftW = bright.Left - clip.Left;
                if (leftW > 0)
                {
                    Win32.BitBlt(_backDc, clip.Left, bright.Top, leftW, bright.Height,
                        _surface.DimmedDc, clip.Left, bright.Top, Win32.SRCCOPY);
                }

                // Right dimmed strip
                int rightW = clip.Right - bright.Right;
                if (rightW > 0)
                {
                    Win32.BitBlt(_backDc, bright.Right, bright.Top, rightW, bright.Height,
                        _surface.DimmedDc, bright.Right, bright.Top, Win32.SRCCOPY);
                }
            }
        }

        // 2. Draw only vector overlays that intersect the dirty clip rectangle
        using (var bg = Graphics.FromHdc(_backDc))
        {
            bg.SetClip(clip);

            if (!hasValidSelection)
            {
                Rectangle hintRect = ComputeInitialHintRect(_lastMousePos);
                _lastHintRect = hintRect;
                if (clip.IntersectsWith(hintRect))
                {
                    DrawInitialHint(bg, hintRect);
                }
            }
            else
            {
                Rectangle annotClip = Rectangle.Intersect(clip, _selection);
                if (annotClip.Width > 0 && annotClip.Height > 0)
                {
                    GraphicsState state = bg.Save();
                    bg.SetClip(annotClip);
                    bg.SmoothingMode = SmoothingMode.AntiAlias;
                    bg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    bg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                    for (int i = 0; i < _annotations.Count; i++)
                    {
                        AnnotationItem item = _annotations[i];
                        if (item.GetBounds().IntersectsWith(annotClip))
                        {
                            item.Draw(bg, Point.Empty);
                        }
                    }

                    if (_currentAnnotation is not null && _currentAnnotation.GetBounds().IntersectsWith(annotClip))
                    {
                        _currentAnnotation.Draw(bg, Point.Empty);
                    }

                    bg.Restore(state);
                }

                Rectangle chromeBounds = ComputeSelectionChromeRect(_selection);
                _lastSelectionChromeRect = chromeBounds;
                if (clip.IntersectsWith(chromeBounds))
                {
                    DrawSelectionChrome(bg);
                    DrawDimensionsBadge(bg);
                }

                bool showToolbars =
                    _mode != InteractionMode.Selecting &&
                    _mode != InteractionMode.MovingSelection &&
                    _mode != InteractionMode.ResizingSelection;

                if (showToolbars)
                {
                    if (clip.IntersectsWith(InflateShadow(_verticalToolbarRect)) ||
                        clip.IntersectsWith(InflateShadow(_horizontalToolbarRect)))
                    {
                        DrawToolbars(bg, clip);
                    }

                    if (_showColorPopup && clip.IntersectsWith(InflateShadow(_colorPopupRect)))
                    {
                        DrawColorPopup(bg);
                    }

                    if (_hoveredButton is not null && !_showColorPopup)
                    {
                        Rectangle tipRect = ComputeHoveredTooltipRect(bg);
                        _lastTooltipRect = tipRect;
                        if (!tipRect.IsEmpty && clip.IntersectsWith(tipRect))
                        {
                            DrawHoveredTooltip(bg, tipRect);
                        }
                    }
                    else
                    {
                        _lastTooltipRect = Rectangle.Empty;
                    }
                }

                if (!string.IsNullOrEmpty(_hudMessage))
                {
                    Rectangle hudRect = ComputeHudRect(bg, _hudMessage);
                    _lastHudRect = hudRect;
                    if (clip.IntersectsWith(hudRect))
                    {
                        DrawHudPill(bg, _hudMessage, hudRect);
                    }
                }
            }
        }

        // 3. Present only the updated dirty rectangle to screen via single native BitBlt
        IntPtr destHdc = e.Graphics.GetHdc();
        try
        {
            Win32.BitBlt(
                destHdc, clip.X, clip.Y, clip.Width, clip.Height,
                _backDc, clip.X, clip.Y, Win32.SRCCOPY);
        }
        finally
        {
            e.Graphics.ReleaseHdc(destHdc);
        }
    }

    private Rectangle ComputeInitialHintRect(Point cursor)
    {
        int w = _hintBoxSize.Width;
        int h = _hintBoxSize.Height;
        int x = cursor.X + 18;
        int y = cursor.Y + 18;
        if (x + w > Width - 12) x = cursor.X - w - 14;
        if (y + h > Height - 12) y = cursor.Y - h - 14;
        return new Rectangle(x, y, w, h);
    }

    private void DrawInitialHint(Graphics g, Rectangle rect)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        using var path = IconFactory.CreateRoundedRect(rect, 7f);
        using var bg = new SolidBrush(Color.FromArgb(225, 15, 23, 42));
        using var border = new Pen(Color.FromArgb(140, 71, 85, 105), 1f);
        using var fg = new SolidBrush(Color.FromArgb(241, 245, 249));
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        g.FillPath(bg, path);
        g.DrawPath(border, path);
        g.DrawString(InitialHintText, _hintFont, fg, rect, sf);
    }

    private Rectangle ComputeSelectionChromeRect(Rectangle sel)
    {
        if (sel.IsEmpty) return Rectangle.Empty;
        // Include 8 resize handles + dimensions badge above/inside top-left
        int pad = HandleSize + 4;
        Rectangle r = Rectangle.Inflate(sel, pad, pad);
        Rectangle badge = ComputeDimensionsBadgeRect(sel);
        return Rectangle.Union(r, Rectangle.Inflate(badge, 2, 2));
    }

    private Rectangle ComputeDimensionsBadgeRect(Rectangle sel)
    {
        int w = _maxBadgeSize.Width;
        int h = _maxBadgeSize.Height;
        int x = sel.Left;
        int y = sel.Top - h - 6;
        if (y < 6) y = sel.Top + 6;
        if (x + w > Width - 6) x = Width - w - 6;
        return new Rectangle(x, y, w, h);
    }

    private void DrawSelectionChrome(Graphics g)
    {
        using var darkPen = new Pen(Color.FromArgb(180, 15, 23, 42), 1f);
        using var dashedPen = new Pen(Color.White, 1f)
        {
            DashStyle = DashStyle.Custom,
            DashPattern = new[] { 4f, 4f }
        };

        Rectangle borderRect = new(_selection.X, _selection.Y, Math.Max(1, _selection.Width - 1), Math.Max(1, _selection.Height - 1));
        g.DrawRectangle(darkPen, borderRect);
        g.DrawRectangle(dashedPen, borderRect);

        if (_selection.Width >= 16 && _selection.Height >= 16)
        {
            using var fill = new SolidBrush(Color.White);
            using var stroke = new Pen(Color.FromArgb(30, 41, 59), 1f);
            foreach (var (_, rect) in GetResizeHandles())
            {
                g.FillRectangle(fill, rect);
                g.DrawRectangle(stroke, rect);
            }
        }
    }

    private void DrawDimensionsBadge(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        string label = $"{_selection.Width} × {_selection.Height}";
        SizeF size = g.MeasureString(label, _badgeFont);

        float padX = 8f;
        float padY = 4f;
        float w = size.Width + padX * 2;
        float h = size.Height + padY * 2;

        float x = _selection.Left;
        float y = _selection.Top - h - 6;
        if (y < 6) y = _selection.Top + 6;
        if (x + w > Width - 6) x = Width - w - 6;

        var rect = new RectangleF(x, y, w, h);
        using var path = IconFactory.CreateRoundedRect(rect, 5f);
        using var bg = new SolidBrush(Color.FromArgb(220, 15, 23, 42));
        using var border = new Pen(Color.FromArgb(120, 148, 163, 184), 1f);
        using var fg = new SolidBrush(Color.White);

        g.FillPath(bg, path);
        g.DrawPath(border, path);
        g.DrawString(label, _badgeFont, fg, x + padX, y + padY);
    }

    private void LayoutToolbars()
    {
        _toolbarButtons.Clear();

        ToolbarButtonKind[] verticalKinds =
        {
            ToolbarButtonKind.ToolPen,
            ToolbarButtonKind.ToolLine,
            ToolbarButtonKind.ToolArrow,
            ToolbarButtonKind.ToolRectangle,
            ToolbarButtonKind.ToolHighlighter,
            ToolbarButtonKind.ToolText,
            ToolbarButtonKind.ColorPicker,
            ToolbarButtonKind.Undo
        };

        ToolbarButtonKind[] horizontalKinds =
        {
            ToolbarButtonKind.ActionCopy,
            ToolbarButtonKind.ActionSave,
            ToolbarButtonKind.ActionClose
        };

        int vWidth = ToolbarButtonSize + ToolbarPadding * 2;
        int vHeight = verticalKinds.Length * ToolbarButtonSize + ToolbarPadding * 2;

        int hWidth = horizontalKinds.Length * ToolbarButtonSize + ToolbarPadding * 2;
        int hHeight = ToolbarButtonSize + ToolbarPadding * 2;

        Rectangle monitor = GetMonitorClientBounds(_selection);

        int hx = _selection.Right - hWidth;
        int hy = _selection.Bottom + ToolbarGap;
        if (hy + hHeight > monitor.Bottom - 6)
        {
            hy = _selection.Top - hHeight - ToolbarGap;
            if (hy < monitor.Top + 6)
            {
                hy = _selection.Bottom - hHeight - ToolbarGap;
            }
        }
        hx = Math.Clamp(hx, monitor.Left + 6, Math.Max(monitor.Left + 6, monitor.Right - hWidth - 6));
        _horizontalToolbarRect = new Rectangle(hx, hy, hWidth, hHeight);

        int vx = _selection.Right + ToolbarGap;
        int vy = _selection.Bottom - vHeight;
        if (vx + vWidth > monitor.Right - 6)
        {
            vx = _selection.Left - vWidth - ToolbarGap;
            if (vx < monitor.Left + 6)
            {
                vx = _selection.Right - vWidth - ToolbarGap;
            }
        }
        vy = Math.Clamp(vy, monitor.Top + 6, Math.Max(monitor.Top + 6, monitor.Bottom - vHeight - 6));

        var candidateV = new Rectangle(vx, vy, vWidth, vHeight);
        if (candidateV.IntersectsWith(_horizontalToolbarRect))
        {
            vy = Math.Max(monitor.Top + 6, _horizontalToolbarRect.Top - vHeight - ToolbarGap);
            candidateV = new Rectangle(vx, vy, vWidth, vHeight);
        }
        _verticalToolbarRect = candidateV;

        for (int i = 0; i < verticalKinds.Length; i++)
        {
            var r = new Rectangle(
                _verticalToolbarRect.X + ToolbarPadding,
                _verticalToolbarRect.Y + ToolbarPadding + i * ToolbarButtonSize,
                ToolbarButtonSize,
                ToolbarButtonSize);
            _toolbarButtons.Add(new ToolbarButton(verticalKinds[i], r, GetTooltip(verticalKinds[i])));
        }

        for (int i = 0; i < horizontalKinds.Length; i++)
        {
            var r = new Rectangle(
                _horizontalToolbarRect.X + ToolbarPadding + i * ToolbarButtonSize,
                _horizontalToolbarRect.Y + ToolbarPadding,
                ToolbarButtonSize,
                ToolbarButtonSize);
            _toolbarButtons.Add(new ToolbarButton(horizontalKinds[i], r, GetTooltip(horizontalKinds[i])));
        }

        LayoutColorPopup();
    }

    private void LayoutColorPopup()
    {
        _colorSwatches.Clear();

        ToolbarButton? colorBtn = _toolbarButtons.FirstOrDefault(b => b.Kind == ToolbarButtonKind.ColorPicker);
        if (colorBtn is null) return;

        const int cols = 5;
        const int rows = 2;
        const int swatchSize = 22;
        const int gap = 5;
        const int pad = 8;
        const int customBtnHeight = 24;

        int popupW = cols * swatchSize + (cols - 1) * gap + pad * 2;
        int popupH = rows * swatchSize + (rows - 1) * gap + pad * 2 + gap + customBtnHeight;

        Rectangle monitor = GetMonitorClientBounds(_selection);

        int px = _verticalToolbarRect.Left - popupW - 6;
        if (px < monitor.Left + 6)
        {
            px = _verticalToolbarRect.Right + 6;
        }
        int py = colorBtn.Bounds.Top - 10;
        py = Math.Clamp(py, monitor.Top + 6, Math.Max(monitor.Top + 6, monitor.Bottom - popupH - 6));

        _colorPopupRect = new Rectangle(px, py, popupW, popupH);

        for (int i = 0; i < PresetColors.Length; i++)
        {
            int col = i % cols;
            int row = i / cols;
            var rect = new Rectangle(
                px + pad + col * (swatchSize + gap),
                py + pad + row * (swatchSize + gap),
                swatchSize,
                swatchSize);
            _colorSwatches.Add((PresetColors[i], rect));
        }

        _customColorButtonRect = new Rectangle(
            px + pad,
            py + pad + rows * (swatchSize + gap),
            popupW - pad * 2,
            customBtnHeight);
    }

    private void DrawToolbars(Graphics g, Rectangle clip)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        if (clip.IntersectsWith(InflateShadow(_verticalToolbarRect)))
        {
            DrawToolbarSurface(g, _verticalToolbarRect);
        }
        if (clip.IntersectsWith(InflateShadow(_horizontalToolbarRect)))
        {
            DrawToolbarSurface(g, _horizontalToolbarRect);
        }

        foreach (ToolbarButton btn in _toolbarButtons)
        {
            if (!clip.IntersectsWith(btn.Bounds)) continue;

            bool isSelected = IsButtonSelected(btn.Kind);
            bool isHovered = _hoveredButton == btn.Kind;
            bool isDisabled = btn.Kind == ToolbarButtonKind.Undo && _annotations.Count == 0;

            if (isSelected)
            {
                using var path = IconFactory.CreateRoundedRect(btn.Bounds, 6f);
                using var fill = new SolidBrush(Color.FromArgb(65, 56, 189, 248));
                using var border = new Pen(Color.FromArgb(200, 56, 189, 248), 1f);
                g.FillPath(fill, path);
                g.DrawPath(border, path);
            }
            else if (isHovered && !isDisabled)
            {
                using var path = IconFactory.CreateRoundedRect(btn.Bounds, 6f);
                using var fill = new SolidBrush(Color.FromArgb(45, 255, 255, 255));
                g.FillPath(fill, path);
            }

            Color iconColor = isDisabled
                ? Color.FromArgb(100, 148, 163, 184)
                : isSelected
                    ? Color.FromArgb(125, 211, 252)
                    : btn.Kind == ToolbarButtonKind.ActionClose && isHovered
                        ? Color.FromArgb(248, 113, 113)
                        : Color.FromArgb(241, 245, 249);

            DrawToolbarGlyph(g, btn.Kind, btn.Bounds, iconColor);
        }
    }

    private static void DrawToolbarSurface(Graphics g, Rectangle rect)
    {
        var shadowRect = new RectangleF(rect.X + 1, rect.Y + 2, rect.Width, rect.Height);
        using (var shadowPath = IconFactory.CreateRoundedRect(shadowRect, 8f))
        using (var shadowBrush = new SolidBrush(Color.FromArgb(90, 0, 0, 0)))
        {
            g.FillPath(shadowBrush, shadowPath);
        }

        using var path = IconFactory.CreateRoundedRect(rect, 8f);
        using var bg = new SolidBrush(Color.FromArgb(240, 15, 23, 42));
        using var border = new Pen(Color.FromArgb(160, 71, 85, 105), 1f);
        g.FillPath(bg, path);
        g.DrawPath(border, path);
    }

    private void DrawToolbarGlyph(Graphics g, ToolbarButtonKind kind, Rectangle r, Color color)
    {
        float cx = r.X + r.Width / 2f;
        float cy = r.Y + r.Height / 2f;

        using var pen = new Pen(color, 1.8f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        using var brush = new SolidBrush(color);

        switch (kind)
        {
            case ToolbarButtonKind.ToolPen:
                g.DrawLine(pen, cx - 6, cy + 6, cx + 5, cy - 5);
                g.DrawLine(pen, cx - 7, cy + 7, cx - 3, cy + 6);
                g.DrawLine(pen, cx + 2, cy - 6, cx + 6, cy - 2);
                break;

            case ToolbarButtonKind.ToolLine:
                g.DrawLine(pen, cx - 7, cy + 7, cx + 7, cy - 7);
                break;

            case ToolbarButtonKind.ToolArrow:
                g.DrawLine(pen, cx - 7, cy + 7, cx + 6, cy - 6);
                g.DrawLines(pen, new[]
                {
                    new PointF(cx - 1, cy - 6),
                    new PointF(cx + 6, cy - 6),
                    new PointF(cx + 6, cy + 1)
                });
                break;

            case ToolbarButtonKind.ToolRectangle:
                g.DrawRectangle(pen, cx - 7, cy - 5.5f, 14, 11);
                break;

            case ToolbarButtonKind.ToolHighlighter:
                using (var hlPen = new Pen(Color.FromArgb(170, color), 5f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                })
                {
                    g.DrawLine(hlPen, cx - 6, cy + 5, cx + 6, cy - 5);
                }
                g.DrawLine(pen, cx - 7, cy + 7, cx + 7, cy + 7);
                break;

            case ToolbarButtonKind.ToolText:
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.DrawString("T", _textGlyphFont, brush, new RectangleF(r.X, r.Y + 1, r.Width, r.Height), sf);
                }
                break;

            case ToolbarButtonKind.ColorPicker:
                var dotRect = new RectangleF(cx - 7, cy - 7, 14, 14);
                using (var cBrush = new SolidBrush(_activeColor))
                using (var ringPen = new Pen(Color.White, 1.5f))
                {
                    g.FillEllipse(cBrush, dotRect);
                    g.DrawEllipse(ringPen, dotRect);
                }
                break;

            case ToolbarButtonKind.Undo:
                g.DrawArc(pen, cx - 6, cy - 3, 12, 10, 210, 200);
                g.DrawLines(pen, new[]
                {
                    new PointF(cx - 6, cy - 6),
                    new PointF(cx - 6, cy - 1),
                    new PointF(cx - 1, cy - 1)
                });
                break;

            case ToolbarButtonKind.ActionCopy:
                g.DrawRectangle(pen, cx - 3, cy - 6, 9, 11);
                g.DrawLines(pen, new[]
                {
                    new PointF(cx - 3, cy - 3),
                    new PointF(cx - 6, cy - 3),
                    new PointF(cx - 6, cy + 7),
                    new PointF(cx + 3, cy + 7),
                    new PointF(cx + 3, cy + 5)
                });
                break;

            case ToolbarButtonKind.ActionSave:
                g.DrawRectangle(pen, cx - 7, cy - 7, 14, 14);
                g.DrawRectangle(pen, cx - 4, cy - 7, 8, 5);
                g.DrawRectangle(pen, cx - 4, cy + 1, 8, 6);
                break;

            case ToolbarButtonKind.ActionClose:
                g.DrawLine(pen, cx - 5.5f, cy - 5.5f, cx + 5.5f, cy + 5.5f);
                g.DrawLine(pen, cx + 5.5f, cy - 5.5f, cx - 5.5f, cy + 5.5f);
                break;
        }
    }

    private void DrawColorPopup(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        DrawToolbarSurface(g, _colorPopupRect);

        foreach (var (color, rect) in _colorSwatches)
        {
            bool selected = color.ToArgb() == _activeColor.ToArgb();
            using var fill = new SolidBrush(color);
            using var path = IconFactory.CreateRoundedRect(rect, 4f);
            g.FillPath(fill, path);

            using var border = new Pen(selected ? Color.FromArgb(56, 189, 248) : Color.FromArgb(140, 255, 255, 255), selected ? 2f : 1f);
            g.DrawPath(border, path);
        }

        bool hoverCustom = _customColorButtonRect.Contains(_lastMousePos);
        using (var btnPath = IconFactory.CreateRoundedRect(_customColorButtonRect, 5f))
        using (var bg = new SolidBrush(hoverCustom ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(35, 255, 255, 255)))
        using (var fg = new SolidBrush(Color.FromArgb(226, 232, 240)))
        using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        {
            g.FillPath(bg, btnPath);
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.DrawString("Custom...", _tooltipFont, fg, _customColorButtonRect, sf);
        }
    }

    private Rectangle ComputeHoveredTooltipRect(Graphics g)
    {
        if (_hoveredButton is null) return Rectangle.Empty;
        ToolbarButton? btn = _toolbarButtons.FirstOrDefault(b => b.Kind == _hoveredButton.Value);
        if (btn is null) return Rectangle.Empty;

        SizeF size = g.MeasureString(btn.Tooltip, _tooltipFont);
        int w = (int)Math.Ceiling(size.Width) + 16;
        int h = (int)Math.Ceiling(size.Height) + 8;

        bool isHorizontal = btn.Kind is ToolbarButtonKind.ActionCopy or ToolbarButtonKind.ActionSave or ToolbarButtonKind.ActionClose;
        int x, y;
        if (isHorizontal)
        {
            x = btn.Bounds.Left + (btn.Bounds.Width - w) / 2;
            y = _horizontalToolbarRect.Bottom + 6;
            if (y + h > Height - 6) y = _horizontalToolbarRect.Top - h - 6;
        }
        else
        {
            x = _verticalToolbarRect.Right + 6;
            if (x + w > Width - 6) x = _verticalToolbarRect.Left - w - 6;
            y = btn.Bounds.Top + (btn.Bounds.Height - h) / 2;
        }

        x = Math.Clamp(x, 6, Math.Max(6, Width - w - 6));
        y = Math.Clamp(y, 6, Math.Max(6, Height - h - 6));
        return new Rectangle(x, y, w, h);
    }

    private void DrawHoveredTooltip(Graphics g, Rectangle rect)
    {
        if (_hoveredButton is null) return;
        ToolbarButton? btn = _toolbarButtons.FirstOrDefault(b => b.Kind == _hoveredButton.Value);
        if (btn is null) return;

        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        using var path = IconFactory.CreateRoundedRect(rect, 5f);
        using var bg = new SolidBrush(Color.FromArgb(235, 15, 23, 42));
        using var border = new Pen(Color.FromArgb(140, 100, 116, 139), 1f);
        using var fg = new SolidBrush(Color.White);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        g.FillPath(bg, path);
        g.DrawPath(border, path);
        g.DrawString(btn.Tooltip, _tooltipFont, fg, rect, sf);
    }

    private Rectangle ComputeHudRect(Graphics g, string text)
    {
        SizeF size = g.MeasureString(text, _hudFont);
        int w = (int)Math.Ceiling(size.Width) + 24;
        int h = (int)Math.Ceiling(size.Height) + 12;

        int x = _selection.Left + (_selection.Width - w) / 2;
        int y = _selection.Top + 12;
        x = Math.Clamp(x, 10, Math.Max(10, Width - w - 10));
        y = Math.Clamp(y, 10, Math.Max(10, Height - h - 10));
        return new Rectangle(x, y, w, h);
    }

    private void DrawHudPill(Graphics g, string text, Rectangle rect)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        using var path = IconFactory.CreateRoundedRect(rect, 6f);
        using var bg = new SolidBrush(Color.FromArgb(230, 15, 23, 42));
        using var border = new Pen(Color.FromArgb(180, 56, 189, 248), 1f);
        using var fg = new SolidBrush(Color.White);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        g.FillPath(bg, path);
        g.DrawPath(border, path);
        g.DrawString(text, _hudFont, fg, rect, sf);
    }

    private void InvalidateRect(Rectangle r)
    {
        if (r.Width > 0 && r.Height > 0)
        {
            Invalidate(Rectangle.Inflate(r, 3, 3));
        }
    }

    private void InvalidateToolbars()
    {
        InvalidateRect(InflateShadow(_verticalToolbarRect));
        InvalidateRect(InflateShadow(_horizontalToolbarRect));
        InvalidateRect(_lastTooltipRect);
        if (!_colorPopupRect.IsEmpty)
        {
            InvalidateRect(InflateShadow(_colorPopupRect));
        }
    }

    private static Rectangle InflateShadow(Rectangle r) =>
        r.IsEmpty ? Rectangle.Empty : new Rectangle(r.X - 2, r.Y - 2, r.Width + 6, r.Height + 6);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        _lastMousePos = e.Location;

        if (e.Button == MouseButtons.Right)
        {
            if (_activeTextBox is not null)
            {
                CancelActiveTextBox();
                return;
            }
            if (_showColorPopup)
            {
                _showColorPopup = false;
                InvalidateRect(InflateShadow(_colorPopupRect));
                InvalidateRect(_verticalToolbarRect);
                return;
            }
            if (_activeTool != AnnotationTool.None)
            {
                _activeTool = AnnotationTool.None;
                UpdateCursor(e.Location);
                InvalidateRect(_verticalToolbarRect);
                return;
            }
            Close();
            return;
        }

        if (e.Button != MouseButtons.Left) return;

        if (_activeTextBox is not null)
        {
            CommitActiveTextBox();
        }

        if (_showColorPopup)
        {
            foreach (var (color, rect) in _colorSwatches)
            {
                if (rect.Contains(e.Location))
                {
                    SetActiveColor(color);
                    _showColorPopup = false;
                    InvalidateRect(InflateShadow(_colorPopupRect));
                    InvalidateRect(_verticalToolbarRect);
                    return;
                }
            }

            if (_customColorButtonRect.Contains(e.Location))
            {
                _showColorPopup = false;
                InvalidateRect(InflateShadow(_colorPopupRect));
                OpenCustomColorDialog();
                return;
            }

            if (!_colorPopupRect.Contains(e.Location))
            {
                _showColorPopup = false;
                InvalidateRect(InflateShadow(_colorPopupRect));
                InvalidateRect(_verticalToolbarRect);
                if (HitTestToolbar(e.Location) == ToolbarButtonKind.ColorPicker)
                {
                    return;
                }
            }
            else
            {
                return;
            }
        }

        if (_hasSelection)
        {
            ToolbarButtonKind? hitBtn = HitTestToolbar(e.Location);
            if (hitBtn is not null)
            {
                HandleToolbarClick(hitBtn.Value);
                return;
            }

            ResizeHandle handle = HitTestResizeHandle(e.Location);
            if (handle != ResizeHandle.None)
            {
                InvalidateToolbars();
                _mode = InteractionMode.ResizingSelection;
                _activeHandle = handle;
                _dragStart = e.Location;
                _selectionAtDragStart = _selection;
                return;
            }

            if (_selection.Contains(e.Location))
            {
                if (_activeTool == AnnotationTool.Text)
                {
                    BeginTextEntry(e.Location);
                    return;
                }

                if (_activeTool != AnnotationTool.None)
                {
                    BeginAnnotation(e.Location);
                    return;
                }

                InvalidateToolbars();
                _mode = InteractionMode.MovingSelection;
                _dragStart = e.Location;
                _selectionAtDragStart = _selection;
                return;
            }

            // Starting a fresh selection outside old selection
            InvalidateRect(_lastSelectionChromeRect);
            _lastSelectionChromeRect = Rectangle.Empty;
            InvalidateToolbars();
            _annotations.Clear();
            _redoStack.Clear();
            _activeTool = AnnotationTool.None;
        }
        else
        {
            InvalidateRect(_lastHintRect);
            _lastHintRect = Rectangle.Empty;
        }

        _hasSelection = true;
        _mode = InteractionMode.Selecting;
        _dragStart = e.Location;
        _selection = new Rectangle(e.Location, Size.Empty);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point prevMouse = _lastMousePos;
        _lastMousePos = e.Location;

        switch (_mode)
        {
            case InteractionMode.Selecting:
            {
                Rectangle oldChrome = _lastSelectionChromeRect;
                _selection = NormalizeRect(_dragStart, e.Location);
                Rectangle newChrome = ComputeSelectionChromeRect(_selection);
                InvalidateSelectionDelta(oldChrome, newChrome);
                return;
            }

            case InteractionMode.MovingSelection:
            {
                Rectangle oldChrome = _lastSelectionChromeRect;
                int dx = e.X - _dragStart.X;
                int dy = e.Y - _dragStart.Y;
                int nx = Math.Clamp(_selectionAtDragStart.X + dx, 0, Width - _selectionAtDragStart.Width);
                int ny = Math.Clamp(_selectionAtDragStart.Y + dy, 0, Height - _selectionAtDragStart.Height);
                _selection = new Rectangle(nx, ny, _selectionAtDragStart.Width, _selectionAtDragStart.Height);
                Rectangle newChrome = ComputeSelectionChromeRect(_selection);
                InvalidateSelectionDelta(oldChrome, newChrome);
                return;
            }

            case InteractionMode.ResizingSelection:
            {
                Rectangle oldChrome = _lastSelectionChromeRect;
                ApplyResize(e.Location);
                Rectangle newChrome = ComputeSelectionChromeRect(_selection);
                InvalidateSelectionDelta(oldChrome, newChrome);
                return;
            }

            case InteractionMode.DrawingAnnotation:
                UpdateAnnotation(prevMouse, e.Location);
                return;
        }

        if (!_hasSelection)
        {
            Rectangle oldHint = _lastHintRect;
            Rectangle newHint = ComputeInitialHintRect(e.Location);
            if (oldHint != newHint)
            {
                InvalidateRect(oldHint);
                InvalidateRect(newHint);
            }
            return;
        }

        ToolbarButtonKind? hovered = HitTestToolbar(e.Location);
        if (hovered != _hoveredButton)
        {
            _hoveredButton = hovered;
            InvalidateToolbars();
        }
        else if (_showColorPopup &&
                 (_customColorButtonRect.Contains(prevMouse) != _customColorButtonRect.Contains(e.Location)))
        {
            InvalidateRect(_customColorButtonRect);
        }

        UpdateCursor(e.Location);
    }

    private void InvalidateSelectionDelta(Rectangle oldChrome, Rectangle newChrome)
    {
        if (oldChrome.IsEmpty)
        {
            InvalidateRect(newChrome);
            return;
        }

        InvalidateRect(Rectangle.Union(oldChrome, newChrome));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;

        switch (_mode)
        {
            case InteractionMode.Selecting:
                Rectangle oldChrome = _lastSelectionChromeRect;
                _selection = NormalizeRect(_dragStart, e.Location);
                if (_selection.Width < 4 || _selection.Height < 4)
                {
                    _hasSelection = false;
                    _selection = Rectangle.Empty;
                    InvalidateRect(oldChrome);
                    InvalidateRect(ComputeInitialHintRect(e.Location));
                }
                else
                {
                    LayoutToolbars();
                    InvalidateRect(ComputeSelectionChromeRect(_selection));
                    InvalidateToolbars();
                }
                _mode = InteractionMode.None;
                break;

            case InteractionMode.MovingSelection:
            case InteractionMode.ResizingSelection:
                _mode = InteractionMode.None;
                _activeHandle = ResizeHandle.None;
                LayoutToolbars();
                InvalidateToolbars();
                break;

            case InteractionMode.DrawingAnnotation:
                FinishAnnotation();
                _mode = InteractionMode.None;
                InvalidateRect(_verticalToolbarRect); // Enable Undo button
                break;
        }

        UpdateCursor(e.Location);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button == MouseButtons.Left &&
            _hasSelection &&
            _activeTool == AnnotationTool.None &&
            _selection.Contains(e.Location) &&
            HitTestToolbar(e.Location) is null &&
            HitTestResizeHandle(e.Location) == ResizeHandle.None)
        {
            CopySelectionToClipboardAndClose();
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        int delta = Math.Sign(e.Delta);
        if (delta == 0) return;

        if (_activeTool == AnnotationTool.Text)
        {
            _fontSize = Math.Clamp(_fontSize + delta * 2f, 10f, 72f);
            _settings.FontSize = _fontSize;
            if (_activeTextBox is not null)
            {
                _activeTextBox.Font = new Font("Segoe UI", _fontSize, FontStyle.Bold, GraphicsUnit.Point);
                ResizeActiveTextBox();
            }
            ShowHud($"Font: {_fontSize:0} pt");
        }
        else
        {
            _strokeWidth = Math.Clamp(_strokeWidth + delta * 1f, 1f, 24f);
            _settings.StrokeWidth = _strokeWidth;
            ShowHud($"Size: {_strokeWidth:0} px");
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (_activeTextBox is not null && _activeTextBox.Focused)
        {
            if (e.KeyCode == Keys.Escape)
            {
                CancelActiveTextBox();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            return;
        }

        if (e.KeyCode == Keys.Escape)
        {
            if (_showColorPopup)
            {
                _showColorPopup = false;
                InvalidateRect(InflateShadow(_colorPopupRect));
                InvalidateRect(_verticalToolbarRect);
            }
            else
            {
                Close();
            }
            e.Handled = true;
            return;
        }

        if (e.Control && e.KeyCode == Keys.A)
        {
            SelectCurrentMonitorOrFullScreen();
            e.Handled = true;
            return;
        }

        if (!_hasSelection) return;

        if ((e.Control && e.KeyCode == Keys.C) || e.KeyCode == Keys.Enter)
        {
            CopySelectionToClipboardAndClose();
            e.Handled = true;
        }
        else if (e.Control && e.KeyCode == Keys.S)
        {
            SaveSelectionAndClose();
            e.Handled = true;
        }
        else if (e.Control && e.KeyCode == Keys.Z)
        {
            if (e.Shift) Redo();
            else Undo();
            e.Handled = true;
        }
        else if (e.Control && e.KeyCode == Keys.Y)
        {
            Redo();
            e.Handled = true;
        }
    }

    private void SelectCurrentMonitorOrFullScreen()
    {
        Rectangle monitor = GetMonitorClientBounds(new Rectangle(_lastMousePos, new Size(1, 1)));
        if (_hasSelection && _selection == monitor)
        {
            _selection = new Rectangle(0, 0, Width, Height);
        }
        else
        {
            _selection = monitor;
        }

        _hasSelection = true;
        _mode = InteractionMode.None;
        LayoutToolbars();
        Invalidate();
    }

    private void BeginAnnotation(Point start)
    {
        _mode = InteractionMode.DrawingAnnotation;
        _currentAnnotation = _activeTool switch
        {
            AnnotationTool.Pen => new PenAnnotation(_activeColor, _strokeWidth, start),
            AnnotationTool.Highlighter => new HighlighterAnnotation(_activeColor, _strokeWidth, start),
            AnnotationTool.Line => new LineAnnotation(_activeColor, _strokeWidth, start),
            AnnotationTool.Arrow => new ArrowAnnotation(_activeColor, _strokeWidth, start),
            AnnotationTool.Rectangle => new RectangleAnnotation(_activeColor, _strokeWidth, start),
            _ => null
        };

        if (_currentAnnotation is not null)
        {
            _lastCurrentAnnotationRect = _currentAnnotation.GetBounds();
            InvalidateRect(Rectangle.Intersect(_lastCurrentAnnotationRect, _selection));
        }
    }

    private void UpdateAnnotation(Point prev, Point current)
    {
        if (_currentAnnotation is null) return;

        bool constrain = (ModifierKeys & Keys.Shift) != 0;

        switch (_currentAnnotation)
        {
            case PenAnnotation pen:
            {
                pen.AddPoint(current);
                int pad = (int)MathF.Ceiling(pen.StrokeWidth) + 6;
                Rectangle seg = Rectangle.Inflate(NormalizeRect(prev, current), pad, pad);
                InvalidateRect(Rectangle.Intersect(seg, _selection));
                break;
            }

            case HighlighterAnnotation hl:
            {
                hl.AddPoint(current);
                int pad = (int)MathF.Ceiling(hl.EffectiveWidth) + 6;
                Rectangle seg = Rectangle.Inflate(NormalizeRect(prev, current), pad, pad);
                InvalidateRect(Rectangle.Intersect(seg, _selection));
                break;
            }

            case LineAnnotation line:
                line.End = constrain ? SnapLine45(line.Start, current) : current;
                InvalidateShapeUpdate(line);
                break;

            case ArrowAnnotation arrow:
                arrow.End = constrain ? SnapLine45(arrow.Start, current) : current;
                InvalidateShapeUpdate(arrow);
                break;

            case RectangleAnnotation rect:
                rect.End = constrain ? SnapSquare(rect.Start, current) : current;
                InvalidateShapeUpdate(rect);
                break;
        }
    }

    private void InvalidateShapeUpdate(AnnotationItem item)
    {
        Rectangle newBounds = item.GetBounds();
        Rectangle dirty = _lastCurrentAnnotationRect.IsEmpty
            ? newBounds
            : Rectangle.Union(_lastCurrentAnnotationRect, newBounds);
        _lastCurrentAnnotationRect = newBounds;
        InvalidateRect(Rectangle.Intersect(dirty, _selection));
    }

    private void FinishAnnotation()
    {
        if (_currentAnnotation is null) return;

        _annotations.Add(_currentAnnotation);
        _redoStack.Clear();
        _currentAnnotation = null;
        _lastCurrentAnnotationRect = Rectangle.Empty;
    }

    private void BeginTextEntry(Point location)
    {
        CommitActiveTextBox();
        _textOrigin = location;

        var tb = new TextBox
        {
            Location = location,
            Font = new Font("Segoe UI", _fontSize, FontStyle.Bold, GraphicsUnit.Point),
            ForeColor = _activeColor,
            BackColor = Color.FromArgb(24, 32, 48),
            BorderStyle = BorderStyle.FixedSingle,
            Multiline = true,
            AcceptsReturn = false,
            WordWrap = false,
            Width = 140,
            Height = (int)(_fontSize * 1.9f)
        };

        tb.TextChanged += (_, _) => ResizeActiveTextBox();
        tb.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && !e.Shift)
            {
                e.SuppressKeyPress = true;
                CommitActiveTextBox();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                CancelActiveTextBox();
            }
        };

        _activeTextBox = tb;
        Controls.Add(tb);
        tb.BringToFront();
        tb.Focus();
    }

    private void ResizeActiveTextBox()
    {
        if (_activeTextBox is null) return;

        string sample = string.IsNullOrEmpty(_activeTextBox.Text) ? "Sample" : _activeTextBox.Text + "W";
        Size measured = TextRenderer.MeasureText(sample, _activeTextBox.Font);
        int maxW = Math.Max(80, _selection.Right - _activeTextBox.Left - 4);
        int maxH = Math.Max(30, _selection.Bottom - _activeTextBox.Top - 4);

        _activeTextBox.Width = Math.Clamp(measured.Width + 16, 120, maxW);
        _activeTextBox.Height = Math.Clamp(measured.Height + 10, (int)(_fontSize * 1.9f), maxH);
    }

    private void CommitActiveTextBox()
    {
        if (_activeTextBox is null) return;

        Rectangle tbRect = _activeTextBox.Bounds;
        string text = _activeTextBox.Text.TrimEnd('\r', '\n');
        Rectangle dirty = tbRect;

        if (!string.IsNullOrWhiteSpace(text))
        {
            var annotation = new TextAnnotation(_activeColor, _fontSize, _textOrigin, text);
            _annotations.Add(annotation);
            _redoStack.Clear();
            dirty = Rectangle.Union(tbRect, annotation.GetBounds());
        }

        Controls.Remove(_activeTextBox);
        _activeTextBox.Dispose();
        _activeTextBox = null;
        Focus();
        InvalidateRect(Rectangle.Intersect(dirty, _selection));
        InvalidateRect(_verticalToolbarRect);
    }

    private void CancelActiveTextBox()
    {
        if (_activeTextBox is null) return;

        Rectangle tbRect = _activeTextBox.Bounds;
        Controls.Remove(_activeTextBox);
        _activeTextBox.Dispose();
        _activeTextBox = null;
        Focus();
        InvalidateRect(tbRect);
    }

    private void HandleToolbarClick(ToolbarButtonKind kind)
    {
        switch (kind)
        {
            case ToolbarButtonKind.ToolPen:
                ToggleTool(AnnotationTool.Pen);
                break;
            case ToolbarButtonKind.ToolLine:
                ToggleTool(AnnotationTool.Line);
                break;
            case ToolbarButtonKind.ToolArrow:
                ToggleTool(AnnotationTool.Arrow);
                break;
            case ToolbarButtonKind.ToolRectangle:
                ToggleTool(AnnotationTool.Rectangle);
                break;
            case ToolbarButtonKind.ToolHighlighter:
                ToggleTool(AnnotationTool.Highlighter);
                break;
            case ToolbarButtonKind.ToolText:
                ToggleTool(AnnotationTool.Text);
                break;
            case ToolbarButtonKind.ColorPicker:
                _showColorPopup = !_showColorPopup;
                InvalidateToolbars();
                break;
            case ToolbarButtonKind.Undo:
                Undo();
                break;
            case ToolbarButtonKind.ActionCopy:
                CopySelectionToClipboardAndClose();
                break;
            case ToolbarButtonKind.ActionSave:
                SaveSelectionAndClose();
                break;
            case ToolbarButtonKind.ActionClose:
                Close();
                break;
        }
    }

    private void ToggleTool(AnnotationTool tool)
    {
        _activeTool = _activeTool == tool ? AnnotationTool.None : tool;
        _showColorPopup = false;
        UpdateCursor(_lastMousePos);
        InvalidateToolbars();
    }

    private void SetActiveColor(Color color)
    {
        _activeColor = color;
        _settings.AnnotationColor = color;
        if (_activeTextBox is not null)
        {
            _activeTextBox.ForeColor = color;
        }
    }

    private void OpenCustomColorDialog()
    {
        _showingDialog = true;
        TopMost = false;
        try
        {
            using var dlg = new ColorDialog
            {
                Color = _activeColor,
                FullOpen = true
            };
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                SetActiveColor(dlg.Color);
            }
        }
        finally
        {
            TopMost = true;
            _showingDialog = false;
            Activate();
            InvalidateToolbars();
        }
    }

    private void Undo()
    {
        if (_annotations.Count == 0) return;
        AnnotationItem last = _annotations[^1];
        _annotations.RemoveAt(_annotations.Count - 1);
        _redoStack.Push(last);
        InvalidateRect(Rectangle.Intersect(last.GetBounds(), _selection));
        InvalidateRect(_verticalToolbarRect);
    }

    private void Redo()
    {
        if (_redoStack.Count == 0) return;
        AnnotationItem item = _redoStack.Pop();
        _annotations.Add(item);
        InvalidateRect(Rectangle.Intersect(item.GetBounds(), _selection));
        InvalidateRect(_verticalToolbarRect);
    }

    private Bitmap RenderFinalImage()
    {
        CommitActiveTextBox();

        Bitmap result = _surface.CropToBitmap(_selection);
        using var g = Graphics.FromImage(result);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        Point offset = _selection.Location;
        foreach (AnnotationItem item in _annotations)
        {
            item.Draw(g, offset);
        }

        return result;
    }

    private void CopySelectionToClipboardAndClose()
    {
        if (!_hasSelection || _selection.Width <= 0 || _selection.Height <= 0) return;

        using Bitmap finalImg = RenderFinalImage();
        Clipboard.SetImage(finalImg);
        Close();
    }

    private void SaveSelectionAndClose()
    {
        if (!_hasSelection || _selection.Width <= 0 || _selection.Height <= 0) return;

        using Bitmap finalImg = RenderFinalImage();

        string saveDir = string.IsNullOrWhiteSpace(_settings.DefaultSaveFolder)
            ? AppSettings.GetDefaultPicturesFolder()
            : _settings.DefaultSaveFolder;

        try
        {
            Directory.CreateDirectory(saveDir);
        }
        catch
        {
            saveDir = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        }

        bool preferJpg = string.Equals(_settings.DefaultImageFormat, "jpg", StringComparison.OrdinalIgnoreCase);
        string ext = preferJpg ? "jpg" : "png";
        string timestamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");

        _showingDialog = true;
        TopMost = false;
        try
        {
            using var dlg = new SaveFileDialog
            {
                Title = "Save Screenshot — SnapIt",
                InitialDirectory = saveDir,
                FileName = $"SnapIt_{timestamp}.{ext}",
                Filter = "PNG Image (*.png)|*.png|JPEG Image (*.jpg;*.jpeg)|*.jpg;*.jpeg|BMP Image (*.bmp)|*.bmp",
                FilterIndex = preferJpg ? 2 : 1,
                AddExtension = true,
                OverwritePrompt = true
            };

            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                string chosenExt = Path.GetExtension(dlg.FileName).ToLowerInvariant();
                if (chosenExt is ".jpg" or ".jpeg")
                {
                    SaveJpegHighQuality(finalImg, dlg.FileName, 95L);
                }
                else if (chosenExt == ".bmp")
                {
                    finalImg.Save(dlg.FileName, ImageFormat.Bmp);
                }
                else
                {
                    finalImg.Save(dlg.FileName, ImageFormat.Png);
                }

                string? chosenDir = Path.GetDirectoryName(dlg.FileName);
                if (!string.IsNullOrWhiteSpace(chosenDir))
                {
                    _settings.DefaultSaveFolder = chosenDir;
                }

                Close();
            }
        }
        finally
        {
            if (!IsDisposed)
            {
                TopMost = true;
                _showingDialog = false;
                Activate();
                Invalidate();
            }
        }
    }

    private static void SaveJpegHighQuality(Bitmap bitmap, string filePath, long quality)
    {
        ImageCodecInfo? jpegCodec = ImageCodecInfo.GetImageEncoders()
            .FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);

        if (jpegCodec is null)
        {
            bitmap.Save(filePath, ImageFormat.Jpeg);
            return;
        }

        using var encoderParams = new EncoderParameters(1);
        encoderParams.Param[0] = new EncoderParameter(Encoder.Quality, quality);
        bitmap.Save(filePath, jpegCodec, encoderParams);
    }

    private void ShowHud(string message)
    {
        InvalidateRect(_lastHudRect);
        _hudMessage = message;
        _hudTimer.Stop();
        _hudTimer.Start();

        int x = Math.Clamp(_selection.Left + (_selection.Width - 160) / 2, 10, Math.Max(10, Width - 170));
        int y = Math.Clamp(_selection.Top + 12, 10, Math.Max(10, Height - 44));
        InvalidateRect(new Rectangle(x - 20, y - 4, 200, 44));
    }

    private bool IsButtonSelected(ToolbarButtonKind kind) => kind switch
    {
        ToolbarButtonKind.ToolPen => _activeTool == AnnotationTool.Pen,
        ToolbarButtonKind.ToolLine => _activeTool == AnnotationTool.Line,
        ToolbarButtonKind.ToolArrow => _activeTool == AnnotationTool.Arrow,
        ToolbarButtonKind.ToolRectangle => _activeTool == AnnotationTool.Rectangle,
        ToolbarButtonKind.ToolHighlighter => _activeTool == AnnotationTool.Highlighter,
        ToolbarButtonKind.ToolText => _activeTool == AnnotationTool.Text,
        ToolbarButtonKind.ColorPicker => _showColorPopup,
        _ => false
    };

    private static string GetTooltip(ToolbarButtonKind kind) => kind switch
    {
        ToolbarButtonKind.ToolPen => "Pen",
        ToolbarButtonKind.ToolLine => "Line (Shift: 45°)",
        ToolbarButtonKind.ToolArrow => "Arrow (Shift: 45°)",
        ToolbarButtonKind.ToolRectangle => "Rectangle (Shift: square)",
        ToolbarButtonKind.ToolHighlighter => "Highlighter",
        ToolbarButtonKind.ToolText => "Text",
        ToolbarButtonKind.ColorPicker => "Color",
        ToolbarButtonKind.Undo => "Undo (Ctrl+Z)",
        ToolbarButtonKind.ActionCopy => "Copy (Ctrl+C)",
        ToolbarButtonKind.ActionSave => "Save (Ctrl+S)",
        ToolbarButtonKind.ActionClose => "Close (Esc)",
        _ => string.Empty
    };

    private ToolbarButtonKind? HitTestToolbar(Point p)
    {
        foreach (ToolbarButton btn in _toolbarButtons)
        {
            if (btn.Bounds.Contains(p)) return btn.Kind;
        }
        return null;
    }

    private IEnumerable<(ResizeHandle Handle, Rectangle Rect)> GetResizeHandles()
    {
        int half = HandleSize / 2;
        int left = _selection.Left;
        int right = _selection.Right;
        int top = _selection.Top;
        int bottom = _selection.Bottom;
        int midX = left + _selection.Width / 2;
        int midY = top + _selection.Height / 2;

        yield return (ResizeHandle.TopLeft, new Rectangle(left - half, top - half, HandleSize, HandleSize));
        yield return (ResizeHandle.Top, new Rectangle(midX - half, top - half, HandleSize, HandleSize));
        yield return (ResizeHandle.TopRight, new Rectangle(right - half, top - half, HandleSize, HandleSize));
        yield return (ResizeHandle.Right, new Rectangle(right - half, midY - half, HandleSize, HandleSize));
        yield return (ResizeHandle.BottomRight, new Rectangle(right - half, bottom - half, HandleSize, HandleSize));
        yield return (ResizeHandle.Bottom, new Rectangle(midX - half, bottom - half, HandleSize, HandleSize));
        yield return (ResizeHandle.BottomLeft, new Rectangle(left - half, bottom - half, HandleSize, HandleSize));
        yield return (ResizeHandle.Left, new Rectangle(left - half, midY - half, HandleSize, HandleSize));
    }

    private ResizeHandle HitTestResizeHandle(Point p)
    {
        foreach (var (handle, rect) in GetResizeHandles())
        {
            Rectangle hit = Rectangle.Inflate(rect, HandleHitPadding, HandleHitPadding);
            if (hit.Contains(p)) return handle;
        }
        return ResizeHandle.None;
    }

    private void ApplyResize(Point current)
    {
        int left = _selectionAtDragStart.Left;
        int right = _selectionAtDragStart.Right;
        int top = _selectionAtDragStart.Top;
        int bottom = _selectionAtDragStart.Bottom;

        int dx = current.X - _dragStart.X;
        int dy = current.Y - _dragStart.Y;

        switch (_activeHandle)
        {
            case ResizeHandle.TopLeft:
                left += dx;
                top += dy;
                break;
            case ResizeHandle.Top:
                top += dy;
                break;
            case ResizeHandle.TopRight:
                right += dx;
                top += dy;
                break;
            case ResizeHandle.Right:
                right += dx;
                break;
            case ResizeHandle.BottomRight:
                right += dx;
                bottom += dy;
                break;
            case ResizeHandle.Bottom:
                bottom += dy;
                break;
            case ResizeHandle.BottomLeft:
                left += dx;
                bottom += dy;
                break;
            case ResizeHandle.Left:
                left += dx;
                break;
        }

        left = Math.Clamp(left, 0, Width);
        right = Math.Clamp(right, 0, Width);
        top = Math.Clamp(top, 0, Height);
        bottom = Math.Clamp(bottom, 0, Height);

        int x = Math.Min(left, right);
        int y = Math.Min(top, bottom);
        int w = Math.Max(4, Math.Abs(right - left));
        int h = Math.Max(4, Math.Abs(bottom - top));
        _selection = new Rectangle(x, y, w, h);
    }

    private void UpdateCursor(Point p)
    {
        if (!_hasSelection)
        {
            Cursor = Cursors.Cross;
            return;
        }

        if (_showColorPopup && _colorPopupRect.Contains(p))
        {
            Cursor = Cursors.Hand;
            return;
        }

        if (HitTestToolbar(p) is not null)
        {
            Cursor = Cursors.Hand;
            return;
        }

        ResizeHandle handle = HitTestResizeHandle(p);
        if (handle != ResizeHandle.None)
        {
            Cursor = handle switch
            {
                ResizeHandle.TopLeft or ResizeHandle.BottomRight => Cursors.SizeNWSE,
                ResizeHandle.TopRight or ResizeHandle.BottomLeft => Cursors.SizeNESW,
                ResizeHandle.Top or ResizeHandle.Bottom => Cursors.SizeNS,
                ResizeHandle.Left or ResizeHandle.Right => Cursors.SizeWE,
                _ => Cursors.Default
            };
            return;
        }

        if (_selection.Contains(p))
        {
            Cursor = _activeTool switch
            {
                AnnotationTool.None => Cursors.SizeAll,
                AnnotationTool.Text => Cursors.IBeam,
                _ => Cursors.Cross
            };
            return;
        }

        Cursor = Cursors.Cross;
    }

    private Rectangle GetMonitorClientBounds(Rectangle referenceClientRect)
    {
        Point screenCenter = new(
            _virtualBounds.X + referenceClientRect.X + referenceClientRect.Width / 2,
            _virtualBounds.Y + referenceClientRect.Y + referenceClientRect.Height / 2);

        Screen screen = Screen.FromPoint(screenCenter);
        return new Rectangle(
            screen.Bounds.X - _virtualBounds.X,
            screen.Bounds.Y - _virtualBounds.Y,
            screen.Bounds.Width,
            screen.Bounds.Height);
    }

    private static Rectangle NormalizeRect(Point a, Point b)
    {
        int x = Math.Min(a.X, b.X);
        int y = Math.Min(a.Y, b.Y);
        int w = Math.Abs(b.X - a.X);
        int h = Math.Abs(b.Y - a.Y);
        return new Rectangle(x, y, w, h);
    }

    private static Point SnapLine45(Point start, Point current)
    {
        double dx = current.X - start.X;
        double dy = current.Y - start.Y;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        double angle = Math.Atan2(dy, dx);
        double snapped = Math.Round(angle / (Math.PI / 4.0)) * (Math.PI / 4.0);
        return new Point(
            start.X + (int)Math.Round(Math.Cos(snapped) * dist),
            start.Y + (int)Math.Round(Math.Sin(snapped) * dist));
    }

    private static Point SnapSquare(Point start, Point current)
    {
        int dx = current.X - start.X;
        int dy = current.Y - start.Y;
        int size = Math.Max(Math.Abs(dx), Math.Abs(dy));
        return new Point(
            start.X + (dx >= 0 ? size : -size),
            start.Y + (dy >= 0 ? size : -size));
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (!_showingDialog && _activeTextBox is null)
        {
            // Keep overlay alive without unexpected closure
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hudTimer.Dispose();
            _activeTextBox?.Dispose();
            _hintFont.Dispose();
            _badgeFont.Dispose();
            _tooltipFont.Dispose();
            _hudFont.Dispose();
            _textGlyphFont.Dispose();
            DisposeBackBuffer();
            _surface.Dispose();
        }
        base.Dispose(disposing);
    }
}
