using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using WinSwitcher.Models;
using WinSwitcher.Native;

namespace WinSwitcher.Services;

/// <summary>
/// 实时枚举可见的顶层窗口，生成候选列表快照。
/// </summary>
public static class WindowEnumerator
{
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, ref NativeMethods.RECT lpRect);

    // 桌面窗口类：explorer.exe 承载桌面图标的窗口，不是可切换的应用窗口。
    // 用类名而非标题过滤，避免误伤标题恰好叫 "Program Manager" 的普通窗口（多语言系统标题也不固定）。
    private static readonly HashSet<string> ExcludedClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
    };

    private static string GetClassNameOf(IntPtr hWnd)
    {
        var sb = new StringBuilder(256);
        int n = NativeMethods.GetClassName(hWnd, sb, sb.Capacity);
        return n > 0 ? sb.ToString() : string.Empty;
    }

    /// <summary>
    /// 返回当前所有符合条件的窗口；传入自身进程 PID 以排除自己。
    /// </summary>
    public static List<WindowInfo> Enumerate(int excludePid)
    {
        var result = new List<WindowInfo>();
        var activePids = new HashSet<int>();
        var activeHwnds = new HashSet<nint>();

        NativeMethods.EnumWindows((hWnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hWnd))
                return true;

            // 过滤桌面窗口（Program Manager / WorkerW），它们不是可切换的应用窗口
            if (ExcludedClasses.Contains(GetClassNameOf(hWnd)))
                return true;

            // 过滤 Cloaked 窗口（UWP/虚拟桌面等隐藏窗口）
            int cloaked = 0;
            NativeMethods.DwmGetWindowAttribute(hWnd, NativeMethods.DWMWA_CLOAKED, out cloaked, sizeof(int));
            if (cloaked != 0)
                return true;

            int length = NativeMethods.GetWindowTextLength(hWnd);
            if (length == 0)
                return true;

            var sb = new StringBuilder(length + 1);
            NativeMethods.GetWindowText(hWnd, sb, sb.Capacity);
            string title = sb.ToString();
            if (string.IsNullOrWhiteSpace(title))
                return true;

            // 过滤工具窗口（有 owner 的浮窗通常不独立列出）
            if (NativeMethods.GetWindow(hWnd, NativeMethods.GW_OWNER) != IntPtr.Zero)
                return true;

            // 过滤 WS_EX_TOOLWINDOW 工具窗/悬浮面板，但保留同时带 WS_EX_APPWINDOW 的
            // （这类通常是用户想切换的主窗口，审查 #10）
            int exStyle = NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_EXSTYLE);
            bool isToolWindow = (exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0;
            bool isAppWindow = (exStyle & NativeMethods.WS_EX_APPWINDOW) != 0;
            if (isToolWindow && !isAppWindow)
                return true;

            NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == excludePid || pid == 0)
                return true;

            activePids.Add((int)pid);
            activeHwnds.Add(hWnd);

            // 进程名与图标一次性从缓存取（未命中才查进程），避免每个窗口都 GetProcessById（审查 #13）；
            // 传入 hWnd 供提权进程（如任务管理器）读不到路径时从窗口取图标兜底
            var (processName, icon) = IconCache.Get((int)pid, hWnd);

            // 用窗口矩形中心判断所属显示器
            var r = new NativeMethods.RECT();
            GetWindowRect(hWnd, ref r);
            var center = new NativeMethods.POINT { X = (r.Left + r.Right) / 2, Y = (r.Top + r.Bottom) / 2 };
            nint monitor = NativeMethods.MonitorFromPoint(center, NativeMethods.MONITOR_DEFAULTTONEAREST);

            result.Add(new WindowInfo(hWnd, (int)pid, title, processName, monitor, icon));
            return true;
        }, IntPtr.Zero);

        // 枚举完成 = 一次呼出事件：按本次活跃窗口集合清理失效/过期缓存
        IconCache.PruneStale(activePids, activeHwnds);
        return result;
    }
}
