using System.ComponentModel;
using System.Runtime.InteropServices;

namespace AISwitcher;

internal enum SplitMode { None, TopBottom, LeftRight }

internal sealed class WindowMover
{
    private readonly Dictionary<IntPtr, (WindowInfo Window, Native.WINDOWPLACEMENT Placement)> _originals = new();


    public async Task<bool> Place(WindowInfo window, Rectangle area, bool activate, Rectangle? workArea = null)
    {
        if (!window.StillExists) throw new InvalidOperationException("窗口已关闭，请重新切换。");
        if ((!_originals.TryGetValue(window.Handle, out var saved) || saved.Window.ProcessId != window.ProcessId)
            && Capture(window) is Native.WINDOWPLACEMENT placement)
            _originals[window.Handle] = (window, placement);
        if (Native.IsIconic(window.Handle) || Native.IsZoomed(window.Handle))
        {
            Native.ShowWindowAsync(window.Handle, Native.SW_RESTORE);
            await Task.Delay(100);
        }
        else if (!Native.IsWindowVisible(window.Handle)) Native.ShowWindowAsync(window.Handle, Native.SW_SHOW);

        Move(window.Handle, area);
        await Task.Delay(90); // Allow a cross-monitor DPI change to finish before measuring invisible borders.
        Move(window.Handle, area);
        if (activate) await Activate(window);
        await Task.Delay(50);
        var actual = KeepAboveAppBar(window.Handle, workArea ?? area);
        return Math.Abs(actual.Left - area.Left) < 12 && Math.Abs(actual.Top - area.Top) < 12
            && Math.Abs(actual.Width - area.Width) < 12 && Math.Abs(actual.Height - area.Height) < 12;
    }

    public static (Rectangle First, Rectangle Second) Split(Rectangle area, SplitMode mode)
    {
        if (mode == SplitMode.TopBottom)
        {
            int first = area.Height / 2;
            return (new(area.X, area.Y, area.Width, first), new(area.X, area.Y + first, area.Width, area.Height - first));
        }
        int left = area.Width / 2;
        return (new(area.X, area.Y, left, area.Height), new(area.X + left, area.Y, area.Width - left, area.Height));
    }

    public static async Task<bool> Activate(WindowInfo window)
    {
        if (!window.StillExists) return false;
        if (Native.IsIconic(window.Handle))
        {
            Native.ShowWindowAsync(window.Handle, Native.SW_RESTORE);
            await Task.Delay(115);
        }
        if (!window.StillExists) return false;
        if (!Native.SetForegroundWindow(window.Handle)) Native.BringWindowToTop(window.Handle);
        Raise(window);
        return Native.GetForegroundWindow() == window.Handle;
    }

    public static void Raise(WindowInfo window)
    {
        if (window.StillExists)
            Native.SetWindowPos(window.Handle, IntPtr.Zero, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
    }

    public static Native.WINDOWPLACEMENT? Capture(WindowInfo window)
    {
        var placement = new Native.WINDOWPLACEMENT { length = Marshal.SizeOf<Native.WINDOWPLACEMENT>() };
        return Native.GetWindowPlacement(window.Handle, ref placement) ? placement : null;
    }

    public static bool Restore(WindowInfo window, Native.WINDOWPLACEMENT placement) =>
        window.StillExists && Native.SetWindowPlacement(window.Handle, ref placement);

    private static Rectangle KeepAboveAppBar(IntPtr handle, Rectangle workArea)
    {
        var frame = Native.Frame(handle);
        int overflow = frame.Bottom - workArea.Bottom;
        if (overflow <= 0 || !Native.GetWindowRect(handle, out var raw)) return frame;
        // Windows may enforce an application's minimum height after SetWindowPos.
        Native.SetWindowPos(handle, IntPtr.Zero, raw.Left, raw.Top - overflow, 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
        return Native.Frame(handle);
    }

    private static void Move(IntPtr hwnd, Rectangle area)
    {
        Native.GetWindowRect(hwnd, out var raw);
        var visible = Native.Frame(hwnd);
        int left = Math.Clamp(visible.Left - raw.Left, 0, 32);
        int right = Math.Clamp(raw.Right - visible.Right, 0, 32);
        int top = Math.Clamp(visible.Top - raw.Top, 0, 32);
        int bottom = Math.Clamp(raw.Bottom - visible.Bottom, 0, 32);
        if (!Native.SetWindowPos(hwnd, IntPtr.Zero, area.X - left, area.Y - top,
            area.Width + left + right, area.Height + top + bottom,
            Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法移动窗口。若软件以管理员权限运行，请让两者使用相同权限。");
    }

    public int RestoreOriginals()
    {
        int count = 0;
        foreach (var item in _originals.Values)
        {
            if (Restore(item.Window, item.Placement)) count++;
        }
        _originals.Clear();
        return count;
    }
}
