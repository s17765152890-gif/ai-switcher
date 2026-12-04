using System.Runtime.InteropServices;

namespace AISwitcher;

internal sealed class AppBar : IDisposable
{
    private readonly Form _form;
    private bool _registered, _positioning;
    public bool Registered => _registered;
    public Rectangle ReservedBounds { get; private set; }
    public AppBar(Form form) { _form = form; }
    private Native.APPBARDATA Data() => new() { cbSize = (uint)Marshal.SizeOf<Native.APPBARDATA>(), hWnd = _form.Handle, uCallbackMessage = Native.WM_APPBAR, uEdge = Native.ABE_BOTTOM };

    public void Register()
    {
        if (_registered) return;
        var data = Data();
        if (Native.SHAppBarMessage(Native.ABM_NEW, ref data) == UIntPtr.Zero)
            throw new InvalidOperationException("系统未能为切换条预留空间，请退出后重新启动。");
        _registered = true;
    }

    public void Position(MonitorInfo monitor, int height)
    {
        if (!_registered || _positioning) return;
        _positioning = true;
        try
        {
            var data = Data();
            data.rc = new Native.RECT(new Rectangle(monitor.Bounds.Left, monitor.Bounds.Bottom - height, monitor.Bounds.Width, height));
            Native.SHAppBarMessage(Native.ABM_QUERYPOS, ref data);
            data.rc.Top = data.rc.Bottom - height;
            if (data.rc.ToRectangle() == ReservedBounds && _form.Bounds == ReservedBounds) return;
            Native.SHAppBarMessage(Native.ABM_SETPOS, ref data);
            var rect = data.rc.ToRectangle();
            ReservedBounds = rect;
            if (_form.Bounds != rect) _form.Bounds = rect;
            Native.SetWindowPos(_form.Handle, Native.HWND_TOPMOST, rect.X, rect.Y, rect.Width, rect.Height, Native.SWP_NOACTIVATE);
        }
        finally { _positioning = false; }
    }

    public void Activate()
    {
        if (!_registered) return;
        var data = Data(); Native.SHAppBarMessage(Native.ABM_ACTIVATE, ref data);
    }

    public void WindowPositionChanged()
    {
        if (!_registered || _positioning) return;
        var data = Data(); Native.SHAppBarMessage(Native.ABM_WINDOWPOSCHANGED, ref data);
    }

    public void ExplorerRestarted() { _registered = false; ReservedBounds = Rectangle.Empty; }
    public void Unregister()
    {
        if (!_registered) return;
        _registered = false;
        var data = Data();
        Native.SHAppBarMessage(Native.ABM_REMOVE, ref data);
        ReservedBounds = Rectangle.Empty;
    }
    public void Dispose() => Unregister();
}
