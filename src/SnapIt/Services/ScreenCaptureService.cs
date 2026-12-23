using System.Drawing.Imaging;
using SnapIt.Native;

namespace SnapIt.Services;

/// <summary>
/// Holds native display-format GDI surfaces for both the crisp captured desktop
/// and a pre-baked dimmed backdrop so overlay painting uses zero-conversion BitBlt
/// with no per-frame CPU alpha blending.
/// </summary>
public sealed class ScreenSurface : IDisposable
{
    public Rectangle VirtualBounds { get; }
    public IntPtr BrightDc { get; private set; }
    public IntPtr DimmedDc { get; private set; }

    private IntPtr _brightBitmap;
    private IntPtr _brightOldObj;
    private IntPtr _dimmedBitmap;
    private IntPtr _dimmedOldObj;
    private bool _disposed;

    internal ScreenSurface(
        Rectangle virtualBounds,
        IntPtr brightDc,
        IntPtr brightBitmap,
        IntPtr brightOldObj,
        IntPtr dimmedDc,
        IntPtr dimmedBitmap,
        IntPtr dimmedOldObj)
    {
        VirtualBounds = virtualBounds;
        BrightDc = brightDc;
        _brightBitmap = brightBitmap;
        _brightOldObj = brightOldObj;
        DimmedDc = dimmedDc;
        _dimmedBitmap = dimmedBitmap;
        _dimmedOldObj = dimmedOldObj;
    }

    /// <summary>
    /// Extracts only the requested region (in surface-local pixel coordinates) into a managed 32bpp Bitmap.
    /// </summary>
    public Bitmap CropToBitmap(Rectangle region)
    {
        int w = Math.Max(1, region.Width);
        int h = Math.Max(1, region.Height);

        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        IntPtr destDc = g.GetHdc();
        try
        {
            Win32.BitBlt(destDc, 0, 0, w, h, BrightDc, region.X, region.Y, Win32.SRCCOPY);
        }
        finally
        {
            g.ReleaseHdc(destDc);
        }

        return bmp;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_brightOldObj != IntPtr.Zero && BrightDc != IntPtr.Zero)
        {
            Win32.SelectObject(BrightDc, _brightOldObj);
            _brightOldObj = IntPtr.Zero;
        }
        if (_brightBitmap != IntPtr.Zero)
        {
            Win32.DeleteObject(_brightBitmap);
            _brightBitmap = IntPtr.Zero;
        }
        if (BrightDc != IntPtr.Zero)
        {
            Win32.DeleteDC(BrightDc);
            BrightDc = IntPtr.Zero;
        }

        if (_dimmedOldObj != IntPtr.Zero && DimmedDc != IntPtr.Zero)
        {
            Win32.SelectObject(DimmedDc, _dimmedOldObj);
            _dimmedOldObj = IntPtr.Zero;
        }
        if (_dimmedBitmap != IntPtr.Zero)
        {
            Win32.DeleteObject(_dimmedBitmap);
            _dimmedBitmap = IntPtr.Zero;
        }
        if (DimmedDc != IntPtr.Zero)
        {
            Win32.DeleteDC(DimmedDc);
            DimmedDc = IntPtr.Zero;
        }
    }
}

public static class ScreenCaptureService
{
    public static ScreenSurface CaptureVirtualScreen()
    {
        int x = Win32.GetSystemMetrics(Win32.SM_XVIRTUALSCREEN);
        int y = Win32.GetSystemMetrics(Win32.SM_YVIRTUALSCREEN);
        int width = Win32.GetSystemMetrics(Win32.SM_CXVIRTUALSCREEN);
        int height = Win32.GetSystemMetrics(Win32.SM_CYVIRTUALSCREEN);

        if (width <= 0 || height <= 0)
        {
            Rectangle fallback = SystemInformation.VirtualScreen;
            x = fallback.X;
            y = fallback.Y;
            width = fallback.Width;
            height = fallback.Height;
        }

        IntPtr screenDc = IntPtr.Zero;
        IntPtr brightDc = IntPtr.Zero;
        IntPtr brightBmp = IntPtr.Zero;
        IntPtr brightOld = IntPtr.Zero;
        IntPtr dimmedDc = IntPtr.Zero;
        IntPtr dimmedBmp = IntPtr.Zero;
        IntPtr dimmedOld = IntPtr.Zero;
        IntPtr blackDc = IntPtr.Zero;
        IntPtr blackBmp = IntPtr.Zero;
        IntPtr blackOld = IntPtr.Zero;

        try
        {
            screenDc = Win32.GetDC(IntPtr.Zero);

            // 1. Capture bright virtual desktop into native display-compatible DDB
            brightDc = Win32.CreateCompatibleDC(screenDc);
            brightBmp = Win32.CreateCompatibleBitmap(screenDc, width, height);
            brightOld = Win32.SelectObject(brightDc, brightBmp);

            Win32.BitBlt(
                brightDc, 0, 0, width, height,
                screenDc, x, y,
                Win32.SRCCOPY | Win32.CAPTUREBLT);

            // 2. Pre-bake dimmed desktop into a second native DDB once
            dimmedDc = Win32.CreateCompatibleDC(screenDc);
            dimmedBmp = Win32.CreateCompatibleBitmap(screenDc, width, height);
            dimmedOld = Win32.SelectObject(dimmedDc, dimmedBmp);

            Win32.BitBlt(dimmedDc, 0, 0, width, height, brightDc, 0, 0, Win32.SRCCOPY);

            // 1x1 black pixel stretched with AlphaBlend dims the entire desktop in ~2-3ms natively
            blackDc = Win32.CreateCompatibleDC(screenDc);
            blackBmp = Win32.CreateCompatibleBitmap(screenDc, 1, 1);
            blackOld = Win32.SelectObject(blackDc, blackBmp);
            Win32.PatBlt(blackDc, 0, 0, 1, 1, Win32.BLACKNESS);

            var blend = new Win32.BLENDFUNCTION
            {
                BlendOp = Win32.AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = 130,
                AlphaFormat = 0
            };
            Win32.AlphaBlend(dimmedDc, 0, 0, width, height, blackDc, 0, 0, 1, 1, blend);

            return new ScreenSurface(
                new Rectangle(x, y, width, height),
                brightDc, brightBmp, brightOld,
                dimmedDc, dimmedBmp, dimmedOld);
        }
        catch
        {
            if (brightOld != IntPtr.Zero && brightDc != IntPtr.Zero) Win32.SelectObject(brightDc, brightOld);
            if (brightBmp != IntPtr.Zero) Win32.DeleteObject(brightBmp);
            if (brightDc != IntPtr.Zero) Win32.DeleteDC(brightDc);

            if (dimmedOld != IntPtr.Zero && dimmedDc != IntPtr.Zero) Win32.SelectObject(dimmedDc, dimmedOld);
            if (dimmedBmp != IntPtr.Zero) Win32.DeleteObject(dimmedBmp);
            if (dimmedDc != IntPtr.Zero) Win32.DeleteDC(dimmedDc);

            throw;
        }
        finally
        {
            if (blackOld != IntPtr.Zero && blackDc != IntPtr.Zero) Win32.SelectObject(blackDc, blackOld);
            if (blackBmp != IntPtr.Zero) Win32.DeleteObject(blackBmp);
            if (blackDc != IntPtr.Zero) Win32.DeleteDC(blackDc);
            if (screenDc != IntPtr.Zero) Win32.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}
