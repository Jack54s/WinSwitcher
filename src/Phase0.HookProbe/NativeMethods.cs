using System.Runtime.InteropServices;

namespace Phase0.HookProbe;

internal static class NativeMethods
{
    public delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
    public static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    public static extern short GetKeyState(int nVirtKey);

    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int nVirtKey);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    // 模拟按键：用于骗过前台锁（模拟一次 ALT 按下/松开）
    [DllImport("user32.dll")]
    public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    // 未文档化但稳定有效：以 Alt+Tab 的方式切换窗口，最接近 Win+数字 的激活效果
    [DllImport("user32.dll", SetLastError = true)]
    public static extern void SwitchToThisWindow(IntPtr hWnd, bool fAltTab);

    // ---- 常量 ----
    public const int WH_KEYBOARD_LL = 13;
    public const int WM_KEYDOWN = 0x0100;
    public const int WM_KEYUP = 0x0101;
    public const int WM_SYSKEYDOWN = 0x0104;
    public const int WM_SYSKEYUP = 0x0105;
    public const int VK_LWIN = 0x5B;
    public const int VK_RWIN = 0x5C;
    public const int VK_MENU = 0x12;         // ALT
    public const uint KEYEVENTF_KEYUP = 0x0002;
    public const int SW_RESTORE = 9;
    public const int SW_SHOW = 5;

    public static bool IsWinPressed()
    {
        return (GetKeyState(VK_LWIN) & 0x8000) != 0
            || (GetKeyState(VK_RWIN) & 0x8000) != 0;
    }

    /// <summary>
    /// 尽力把目标窗口置前，并返回"究竟哪种方法生效"的诊断信息。
    /// 依次尝试三种绕过前台锁的方法，每一步用 GetForegroundWindow 校验。
    /// 刻意不调用 SetWindowPos：不移动窗口位置。
    /// </summary>
    public static (bool ok, string detail) TryActivate(IntPtr hwnd)
    {
        if (!IsWindow(hwnd))
            return (false, "窗口句柄无效（目标可能已关闭）");

        if (IsIconic(hwnd))
            ShowWindow(hwnd, SW_RESTORE);
        else
            ShowWindow(hwnd, SW_SHOW);

        // 方法 1：SwitchToThisWindow —— 模拟 Alt+Tab，最接近 Win+数字 的激活效果
        SwitchToThisWindow(hwnd, true);
        if (GetForegroundWindow() == hwnd)
            return (true, "SwitchToThisWindow 成功");

        // 方法 2：模拟一次 ALT 键骗过前台锁，再 SetForegroundWindow
        keybd_event(VK_MENU, 0, 0, UIntPtr.Zero);
        keybd_event(VK_MENU, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        bool sfg1 = SetForegroundWindow(hwnd);
        if (GetForegroundWindow() == hwnd)
            return (true, "ALT + SetForegroundWindow 成功");

        // 方法 3：AttachThreadInput 挂到前台线程输入队列后再置前
        uint fgThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        uint curThread = GetCurrentThreadId();
        bool attached = fgThread != 0 && fgThread != curThread
                        && AttachThreadInput(curThread, fgThread, true);
        bool sfg2 = SetForegroundWindow(hwnd);
        BringWindowToTop(hwnd);
        if (attached)
            AttachThreadInput(curThread, fgThread, false);
        if (GetForegroundWindow() == hwnd)
            return (true, "AttachThreadInput + SetForegroundWindow 成功");

        IntPtr actual = GetForegroundWindow();
        return (false, $"三种方法均失败（SetFG={sfg1}/{sfg2}, 实际前台=0x{actual.ToInt64():X}, 目标=0x{hwnd.ToInt64():X}）");
    }
}
