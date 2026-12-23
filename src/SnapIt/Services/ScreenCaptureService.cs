using SnapIt.Native;

namespace SnapIt.Services;

public sealed record ScreenCaptureResult(Bitmap Bitmap, Rectangle VirtualBounds);

public static class ScreenCaptureService
{
    public static ScreenCaptureResult CaptureVirtualScreen()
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
        IntPtr memDc = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldObj = IntPtr.Zero;

        try
        {
            screenDc = Win32.GetDC(IntPtr.Zero);
            memDc = Win32.CreateCompatibleDC(screenDc);
            hBitmap = Win32.CreateCompatibleBitmap(screenDc, width, height);
            oldObj = Win32.SelectObject(memDc, hBitmap);

            Win32.BitBlt(
                memDc,
                0,
                0,
                width,
                height,
                screenDc,
                x,
                y,
                Win32.SRCCOPY | Win32.CAPTUREBLT);

            Bitmap bitmap = Image.FromHbitmap(hBitmap);
            return new ScreenCaptureResult(bitmap, new Rectangle(x, y, width, height));
        }
        finally
        {
            if (oldObj != IntPtr.Zero && memDc != IntPtr.Zero)
            {
                Win32.SelectObject(memDc, oldObj);
            }
            if (hBitmap != IntPtr.Zero)
            {
                Win32.DeleteObject(hBitmap);
            }
            if (memDc != IntPtr.Zero)
            {
                Win32.DeleteDC(memDc);
            }
            if (screenDc != IntPtr.Zero)
            {
                Win32.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }
    }
}
