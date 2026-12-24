using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using WinSwitcher.Native;

namespace WinSwitcher.Services;

/// <summary>多显示器定位：把悬浮窗居中到鼠标所在显示器。</summary>
public static class DisplayService
{
    /// <summary>
    /// 把窗口居中到鼠标所在显示器的工作区（物理像素定位）。
    /// 用 SetWindowPos 直接给物理像素坐标，绕开 WPF Window.Left/Top 在多显示器不同缩放下
    /// 的 DIP 换算歧义（审查 #5）：先算工作区中心物理坐标，再按该显示器 DPI 把窗口
    /// DIP 尺寸换成物理像素，最后 SetWindowPos 定位，不改尺寸/Z序/激活状态。
    /// </summary>
    public static void CenterWindowOnActiveMonitor(Window window)
    {
        NativeMethods.GetCursorPos(out var cursor);
        IntPtr monitor = NativeMethods.MonitorFromPoint(cursor, NativeMethods.MONITOR_DEFAULTTONEAREST);

        var info = new NativeMethods.MONITORINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfo(monitor, ref info))
        {
            // 查询失败时回退主显示器工作区，避免 info 全 0 让窗口飞到屏幕外（审查 #11）
            monitor = NativeMethods.MonitorFromPoint(default, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
            if (!NativeMethods.GetMonitorInfo(monitor, ref info))
                return; // 连主显示器都查不到则放弃本次定位，保持窗口原位
        }

        int cx = (info.rcWork.Left + info.rcWork.Right) / 2;
        int cy = (info.rcWork.Top + info.rcWork.Bottom) / 2;

        uint dpiX = 96, dpiY = 96;
        if (NativeMethods.GetDpiForMonitor(monitor, NativeMethods.MDT_EFFECTIVE_DPI, out uint dx, out uint dy) == 0)
        {
            dpiX = dx;
            dpiY = dy;
        }

        // 窗口 DIP 尺寸 → 物理像素
        int physW = (int)Math.Round(window.Width * dpiX / 96.0);
        int physH = (int)Math.Round(window.Height * dpiY / 96.0);

        nint hwnd = new WindowInteropHelper(window).Handle;
        NativeMethods.SetWindowPos(
            hwnd, IntPtr.Zero,
            cx - physW / 2, cy - physH / 2,
            0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }
}
