using System.Windows.Threading;
using WinSwitcher.Native;

namespace WinSwitcher.Services;

/// <summary>
/// 把目标窗口置前。
///
/// 关键原则（Phase 1 实测迭代定稿）：
/// 1. 绝不模拟 ALT 按键（keybd_event VK_MENU）——Excel 等程序会把它当成用户真的按了 Alt，
///    触发功能区快捷键提示等副作用；也会污染 Alt+Tab 状态。
    /// 2. 主方法用 SwitchToThisWindow(hwnd, fAltTab=TRUE)：文档明确 TRUE 表示"用 Alt+Tab
    ///    序列切换"，会让系统把该窗口登记为 Alt+Tab 当前窗口并更新 MRU 顺序——这正是
    ///    高亮正确的关键。（之前误用 FALSE，导致窗口不进入 Alt+Tab 正确位置。）
    /// 3. 这个方法本身不产生任何假按键，不会像 keybd_event(VK_MENU) 那样干扰 Excel。
    /// 4. 全程不调用 SetWindowPos 改位置——满足"只在原显示器激活、不移动窗口"的要求。
/// </summary>
public static class WindowActivator
{
    /// <summary>返回 (是否成功, 生效的方法)。</summary>
    public static (bool ok, string detail) Activate(nint hwnd)
    {
        if (!NativeMethods.IsWindow(hwnd))
            return (false, "窗口句柄无效（目标可能已关闭）");

        // 只对最小化窗口做还原；已最大化或正常可见的窗口不调用 ShowWindow。
        // 激活由后面的 SwitchToThisWindow / SetForegroundWindow 负责，无需触碰 show-state，
        // 避免 ShowWindow 对最大化窗口的一次性副作用（首次激活时可能丢失最大化状态）。
        if (NativeMethods.IsIconic(hwnd))
            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);

        uint targetThread = NativeMethods.GetWindowThreadProcessId(hwnd, out _);
        uint curThread = NativeMethods.GetCurrentThreadId();

        // 方法 1（主）：以 Alt+Tab 序列方式切换。fAltTab=TRUE 让系统更新 Alt+Tab 的 MRU，
        // 使该窗口成为 Alt+Tab 面板中的当前窗口；且不产生任何假按键。
        NativeMethods.SwitchToThisWindow(hwnd, true);
        if (NativeMethods.GetForegroundWindow() == hwnd)
            return (true, "SwitchToThisWindow(fAltTab=true)");

        // 方法 2：附加到目标窗口线程后置前（含 SetFocus），无假按键。
        bool attached = targetThread != 0 && targetThread != curThread
                        && NativeMethods.AttachThreadInput(curThread, targetThread, true);
        try
        {
            NativeMethods.BringWindowToTop(hwnd);
            NativeMethods.SetForegroundWindow(hwnd);
            NativeMethods.SetFocus(hwnd);
            if (NativeMethods.GetForegroundWindow() == hwnd)
                return (true, "AttachThreadInput(target)+SetForegroundWindow");
        }
        finally
        {
            if (attached) NativeMethods.AttachThreadInput(curThread, targetThread, false);
        }

        // 方法 3：附加到前台窗口线程（经典前台锁绕过），再置前。
        uint fgThread = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out _);
        bool attachedFg = fgThread != 0 && fgThread != curThread
                          && NativeMethods.AttachThreadInput(curThread, fgThread, true);
        try
        {
            NativeMethods.SetForegroundWindow(hwnd);
            NativeMethods.BringWindowToTop(hwnd);
            if (NativeMethods.GetForegroundWindow() == hwnd)
                return (true, "AttachThreadInput(foreground)+SetForegroundWindow");
        }
        finally
        {
            if (attachedFg) NativeMethods.AttachThreadInput(curThread, fgThread, false);
        }

        return (false, "三种方法均失败");
    }

    /// <summary>
    /// 激活并在判定失败时延时 ~50ms 复核一次前台窗口，避免跨进程异步置前导致的误报（审查 #5）。
    /// 三步紧接着读 GetForegroundWindow 可能仍是旧前台，但稍后系统已把目标置前；
    /// 只有复核后前台仍非目标时才回调 onFailed。用 DispatcherTimer 不阻塞 UI 线程。
    /// </summary>
    public static void ActivateWithRecheck(nint hwnd, Action<string> onFailed, int recheckMs = 50)
    {
        var (ok, detail) = Activate(hwnd);
        if (ok) return;

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(recheckMs) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (NativeMethods.GetForegroundWindow() != hwnd)
                onFailed(detail);
        };
        timer.Start();
    }

    /// <summary>
    /// 钩子回调专用的轻量判定（审查 #2）：仅 IsWindow + GetWindowThreadProcessId 比对 PID，
    /// 纯 user32 微秒级，不查进程启动时间、不写任何状态。
    /// </summary>
    public static bool IsWindowAndPidMatch(Models.Binding binding)
    {
        if (!NativeMethods.IsWindow(binding.Handle))
            return false;
        NativeMethods.GetWindowThreadProcessId(binding.Handle, out uint pid);
        return pid == binding.Pid;
    }

    /// <summary>
    /// 校验绑定是否仍指向有效窗口（HWND + PID + 进程启动时间）。
    /// 不比较标题——标题会随标签页/目录/编辑状态频繁变化，比较它会导致绑定误失效。
    /// 进程启动时间防止 HWND/PID 被系统复用后误激活：HWND 和 PID 都可能被回收重用，
    /// 但同一 (HWND, PID) 的启动时间若变化，说明已是另一个进程。
    /// </summary>
    public static bool IsBindingValid(Models.Binding binding)
    {
        if (!IsWindowAndPidMatch(binding))
            return false;

        // 绑定时若拿不到启动时间（0），退化为仅 HWND+PID 校验，避免误伤
        if (binding.ProcessStartTicks == 0)
            return true;

        long current = ProcessIdentity.GetStartTicks(binding.Pid);
        // 进程刚结束/短暂查询失败返回 0 时，不据此判失效（窗口已关会先被 IsWindow 挡掉）
        return current == 0 || current == binding.ProcessStartTicks;
    }
}
