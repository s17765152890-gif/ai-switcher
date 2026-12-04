using System.Runtime.InteropServices;

namespace AISwitcher;

internal sealed class DockHooks : IDisposable
{
    private readonly DockForm _dock;
    private readonly Native.MouseHook _wheel;
    private readonly Native.ForegroundHook _foreground;
    private readonly IntPtr _wheelHandle, _foregroundHandle;
    private long _lastWheel;

    public DockHooks(DockForm dock, Action<int> wheel, Action<IntPtr> foreground)
    {
        _dock = dock;
        _wheel = (code, message, data) =>
        {
            if (code >= 0 && message.ToInt64() == Native.WM_MOUSEWHEEL && _dock.Visible)
            {
                var hit = Marshal.PtrToStructure<Native.MouseHookData>(data);
                if (_dock.Bounds.Contains(hit.Point) && Native.GetAncestor(Native.WindowFromPoint(hit.Point), 2) == _dock.Handle)
                {
                    long now = Environment.TickCount64;
                    int delta = (short)(hit.MouseData >> 16);
                    if (delta != 0 && now - _lastWheel >= 180)
                    {
                        _lastWheel = now;
                        _dock.BeginInvoke(() => wheel(delta > 0 ? -1 : 1));
                    }
                    return new IntPtr(1);
                }
            }
            return Native.CallNextHookEx(_wheelHandle, code, message, data);
        };
        _foreground = (_, _, window, _, _, _, _) => foreground(window);
        _wheelHandle = Native.SetWindowsHookEx(14, _wheel, Native.GetModuleHandle(null), 0);
        _foregroundHandle = Native.SetWinEventHook(3, 3, IntPtr.Zero, _foreground, 0, 0, 0);
    }

    public bool WheelInstalled => _wheelHandle != IntPtr.Zero;

    public void Dispose()
    {
        if (_wheelHandle != IntPtr.Zero) Native.UnhookWindowsHookEx(_wheelHandle);
        if (_foregroundHandle != IntPtr.Zero) Native.UnhookWinEvent(_foregroundHandle);
        GC.KeepAlive(_wheel);
        GC.KeepAlive(_foreground);
    }
}
