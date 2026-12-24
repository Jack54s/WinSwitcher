using WinSwitcher.Native;

namespace WinSwitcher.Services;

/// <summary>
/// 进程身份识别：用进程启动时间防止 HWND/PID 被系统复用后误激活。
/// 进程启动时间是进程生命期内恒定的值；窗口关闭后 HWND 可能被复用、PID 也可能被回收，
/// 但同一 (HWND, PID) 若启动时间变化，说明已经是另一个进程，绑定应失效。
///
/// 用 OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION) + GetProcessTimes 取创建时间：
/// 只需句柄 + 一次内核查询（微秒级），避免 Process.GetProcessById 内部快照全系统进程
/// 导致一次呼出几十次全表枚举（审查 #1）。
/// </summary>
public static class ProcessIdentity
{
    /// <summary>取进程启动时间的 Ticks；进程已退出或权限不足时返回 0。</summary>
    public static long GetStartTicks(int pid)
    {
        IntPtr hProc = NativeMethods.OpenProcess(
            NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (hProc == IntPtr.Zero) return 0;
        try
        {
            if (!NativeMethods.GetProcessTimes(hProc, out var creation, out _, out _, out _))
                return 0;
            long fileTime = ((long)creation.dwHighDateTime << 32) | creation.dwLowDateTime;
            return DateTime.FromFileTime(fileTime).Ticks; // 与旧 Process.StartTime.Ticks 同为本地时间 Ticks
        }
        catch
        {
            return 0;
        }
        finally
        {
            NativeMethods.CloseHandle(hProc);
        }
    }
}
