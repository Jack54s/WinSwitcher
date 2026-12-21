using System.Runtime.InteropServices;
using WinSwitcher.Native;

namespace WinSwitcher.Services;

/// <summary>多显示器定位：取鼠标所在显示器的工作区，返回其中心点（物理像素）。</summary>
public static class DisplayService
{
    /// <summary>返回鼠标所在显示器工作区的中心点（物理像素坐标）。</summary>
    public static (int x, int y) GetActiveMonitorCenter()
    {
        NativeMethods.GetCursorPos(out var cursor);
        IntPtr monitor = NativeMethods.MonitorFromPoint(cursor, NativeMethods.MONITOR_DEFAULTTONEAREST);

        var info = new NativeMethods.MONITORINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        NativeMethods.GetMonitorInfo(monitor, ref info);

        int cx = (info.rcWork.Left + info.rcWork.Right) / 2;
        int cy = (info.rcWork.Top + info.rcWork.Bottom) / 2;
        return (cx, cy);
    }

    /// <summary>物理像素 → WPF 设备无关单位（DIP），用于设置 Window.Left/Top。</summary>
    public static System.Windows.Point PixelToDip(System.Windows.Window window, int px, int py)
    {
        var source = System.Windows.PresentationSource.FromVisual(window);
        if (source?.CompositionTarget is null)
            return new System.Windows.Point(px, py);

        var transform = source.CompositionTarget.TransformFromDevice;
        return transform.Transform(new System.Windows.Point(px, py));
    }

    /// <summary>
    /// 鼠标所在显示器工作区中心点，换算为 WPF DIP。
    /// 直接从显示器取 DPI，不依赖 PresentationSource——首次 Show 前窗口尚未加载，
    /// PresentationSource.FromVisual 会是 null，用旧方法会把物理像素误当 DIP，导致窗口偏到右下角。
    /// </summary>
    public static System.Windows.Point GetActiveMonitorCenterInDip()
    {
        NativeMethods.GetCursorPos(out var cursor);
        IntPtr monitor = NativeMethods.MonitorFromPoint(cursor, NativeMethods.MONITOR_DEFAULTTONEAREST);

        var info = new NativeMethods.MONITORINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        NativeMethods.GetMonitorInfo(monitor, ref info);

        int cx = (info.rcWork.Left + info.rcWork.Right) / 2;
        int cy = (info.rcWork.Top + info.rcWork.Bottom) / 2;

        uint dpiX = 96, dpiY = 96;
        if (NativeMethods.GetDpiForMonitor(monitor, NativeMethods.MDT_EFFECTIVE_DPI, out uint dx, out uint dy) == 0)
        {
            dpiX = dx;
            dpiY = dy;
        }

        return new System.Windows.Point(cx * 96.0 / dpiX, cy * 96.0 / dpiY);
    }
}
