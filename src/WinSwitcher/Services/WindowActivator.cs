using WinSwitcher.Native;

namespace WinSwitcher.Services;

/// <summary>
/// 把目标窗口置前。Phase 0 实测证明单一方法不可靠，
/// 必须采用"依次尝试 + 逐步校验"的组合拳（4/4 全部成功）。
/// 注意：全程不调用 SetWindowPos，不移动窗口位置。
/// </summary>
public static class WindowActivator
{
    /// <summary>返回 (是否成功, 生效的方法)。</summary>
    public static (bool ok, string detail) Activate(nint hwnd)
    {
        if (!NativeMethods.IsWindow(hwnd))
            return (false, "窗口句柄无效（目标可能已关闭）");

        if (NativeMethods.IsIconic(hwnd))
            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
        else
            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOW);

        // 方法 1：以 Alt+Tab 方式切换，最接近 Win+数字 的原生效果
        NativeMethods.SwitchToThisWindow(hwnd, true);
        if (NativeMethods.GetForegroundWindow() == hwnd)
            return (true, "SwitchToThisWindow");

        // 方法 2：模拟一次 ALT 骗过前台锁，再置前
        NativeMethods.keybd_event(NativeMethods.VK_MENU, 0, 0, UIntPtr.Zero);
        NativeMethods.keybd_event(NativeMethods.VK_MENU, 0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
        NativeMethods.SetForegroundWindow(hwnd);
        if (NativeMethods.GetForegroundWindow() == hwnd)
            return (true, "ALT+SetForegroundWindow");

        // 方法 3：挂到前台线程输入队列后置前
        uint fgThread = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out _);
        uint curThread = NativeMethods.GetCurrentThreadId();
        bool attached = fgThread != 0 && fgThread != curThread
                        && NativeMethods.AttachThreadInput(curThread, fgThread, true);
        NativeMethods.SetForegroundWindow(hwnd);
        NativeMethods.BringWindowToTop(hwnd);
        if (attached)
            NativeMethods.AttachThreadInput(curThread, fgThread, false);
        if (NativeMethods.GetForegroundWindow() == hwnd)
            return (true, "AttachThreadInput+SetForegroundWindow");

        return (false, "三种方法均失败");
    }

    /// <summary>校验绑定是否仍然指向有效窗口（HWND + PID + 标题）。</summary>
    public static bool IsBindingValid(Models.Binding binding)
    {
        if (!NativeMethods.IsWindow(binding.Handle))
            return false;

        NativeMethods.GetWindowThreadProcessId(binding.Handle, out uint pid);
        if (pid != binding.Pid)
            return false;

        var sb = new System.Text.StringBuilder(512);
        NativeMethods.GetWindowText(binding.Handle, sb, sb.Capacity);
        return sb.ToString() == binding.TitleSnapshot;
    }
}
