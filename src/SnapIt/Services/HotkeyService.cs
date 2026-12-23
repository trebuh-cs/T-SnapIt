using SnapIt.Native;

namespace SnapIt.Services;

public sealed class HotkeyService : NativeWindow, IDisposable
{
    private const int HotkeyId = 0x534E; // "SN"
    private bool _isRegistered;
    private bool _disposed;

    public event EventHandler? HotkeyPressed;

    public HotkeyService()
    {
        CreateHandle(new CreateParams());
    }

    public bool Register(uint modifiers, Keys key)
    {
        Unregister();

        if (key == Keys.None)
        {
            return false;
        }

        _isRegistered = Win32.RegisterHotKey(
            Handle,
            HotkeyId,
            modifiers | Win32.MOD_NOREPEAT,
            (uint)key);

        return _isRegistered;
    }

    public void Unregister()
    {
        if (_isRegistered && Handle != IntPtr.Zero)
        {
            Win32.UnregisterHotKey(Handle, HotkeyId);
            _isRegistered = false;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Win32.WM_HOTKEY && m.WParam.ToInt32() == HotkeyId)
        {
            HotkeyPressed?.Invoke(this, EventArgs.Empty);
        }

        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Unregister();
        DestroyHandle();
    }
}
