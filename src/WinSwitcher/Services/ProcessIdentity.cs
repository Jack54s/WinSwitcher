using System.Diagnostics;

namespace WinSwitcher.Services;

/// <summary>
/// 进程身份识别：用进程启动时间防止 HWND/PID 被系统复用后误激活。
/// 进程启动时间是进程生命期内恒定的值；窗口关闭后 HWND 可能被复用、PID 也可能被回收，
/// 但同一 (HWND, PID) 若启动时间变化，说明已经是另一个进程，绑定应失效。
/// </summary>
public static class ProcessIdentity
{
    /// <summary>取进程启动时间的 Ticks；进程已退出或权限不足时返回 0。</summary>
    public static long GetStartTicks(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.StartTime.Ticks;
        }
        catch
        {
            return 0;
        }
    }
}
