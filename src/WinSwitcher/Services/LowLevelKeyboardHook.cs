using System.Diagnostics;
using System.Runtime.InteropServices;
using WinSwitcher.Native;
using Application = System.Windows.Application;

namespace WinSwitcher.Services;

/// <summary>
/// 全局低级键盘钩子：拦截 Win+0…Win+9，按槽位绑定决定吞掉/放行。
///
/// 纪律（Phase 0 实测 + 架构 6.1 + 审查 #2）：
/// - 回调只做极快判定：识别 Win+数字 → 查槽位标志 → 纯 user32 存活比对 → 决定吞掉或放行。
/// - 绝不在回调里激活窗口、查进程启动时间或枚举进程；判定为"已绑定"时只把槽位号投递到主线程，
///   完整校验（含启动时间）与激活由主线程执行，避免钩子超时被系统静默摘钩。
/// - 不做文件 IO、不枚举窗口。
///
/// 只吞数字 keydown，数字 keyup 与 Win keyup 一律放行（Phase 0 实测）：
/// 吞掉 Win keyup 会让系统认为 Win 仍按下，使随后 Alt+I 等全局热键失效；
/// 仅吞数字 keydown 已足够阻止系统默认 Win+数字 行为，且松开 Win 不弹开始菜单。
/// 同时只拦截"纯 Win+数字"，排除带 Ctrl/Shift/Alt 的组合（如 Win+Shift+数字 打开新实例）。
/// </summary>
public sealed class LowLevelKeyboardHook : IDisposable
{
    private readonly SlotStore _slots;
    private readonly Action<int> _activateSlotOnUiThread; // 主线程执行完整校验并激活（入参为槽位号）
    private IntPtr _hookHandle = IntPtr.Zero;
    private NativeMethods.HookProc? _hookProc; // 保持引用，防止被 GC 回收

    // 吞键状态机（纯逻辑，独立可测）：仅用于按住自动重复去重
    private readonly SwallowState _swallow = new();

    public LowLevelKeyboardHook(SlotStore slots, Action<int> activateSlotOnUiThread)
    {
        _slots = slots;
        _activateSlotOnUiThread = activateSlotOnUiThread;
    }

    /// <summary>安装全局钩子。返回是否成功。</summary>
    public bool Install()
    {
        if (_hookHandle != IntPtr.Zero) return true;

        _hookProc = HookCallback;
        using var process = Process.GetCurrentProcess();
        using var module = process.MainModule;
        IntPtr moduleHandle = NativeMethods.GetModuleHandle(module?.ModuleName);

        _hookHandle = NativeMethods.SetWindowsHookEx(
            NativeMethods.WH_KEYBOARD_LL, _hookProc, moduleHandle, 0);

        return _hookHandle != IntPtr.Zero;
    }

    public void Uninstall()
    {
        if (_hookHandle == IntPtr.Zero) return;
        NativeMethods.UnhookWindowsHookEx(_hookHandle);
        _hookHandle = IntPtr.Zero;
        _hookProc = null;
        // 暂停/恢复时清零吞键状态，避免恢复后误吞一次无关按键（审查 #低）
        _swallow.Reset();
    }

    /// <summary>钩子回调：必须在微秒级返回。</summary>
    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            bool isKeyDown = msg == NativeMethods.WM_KEYDOWN || msg == NativeMethods.WM_SYSKEYDOWN;
            bool isKeyUp = msg == NativeMethods.WM_KEYUP || msg == NativeMethods.WM_SYSKEYUP;

            if (isKeyDown || isKeyUp)
            {
                var kb = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
                bool swallow = isKeyDown
                    ? HandleKeyDown((int)kb.vkCode)
                    : HandleKeyUp((int)kb.vkCode);
                if (swallow)
                    return new IntPtr(1);
            }
        }
        // 用原始参数放行，保证下游钩子收到未篡改的消息
        return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    /// <summary>返回 true 表示吞掉按键。</summary>
    private bool HandleKeyDown(int vk)
    {
        // 自动重复：按住 Win+数字 时系统以 ~30Hz 反复投递 keydown，
        // 已吞过的数字只吞掉、不再重复投递激活，避免前台闪烁（审查 #4）
        if (_swallow.IsSwallowedDigit(vk))
            return true;

        if (vk < 0x30 || vk > 0x39)      // 主键盘区 0-9
            return false;
        if (!IsWinDown() || HasOtherModifiers())
            return false;

        int slot = vk - 0x30;

        // 快速路径：槽位无绑定 → 直接放行（最常见情况，零额外开销）
        if (!_slots.HasBinding(slot))
            return false;

        // 回调内只做纯 user32 的 IsWindow + PID 比对（微秒级）；
        // 启动时间校验与失效清除一律放到主线程激活前（审查 #2）
        if (!_slots.IsSlotBindingAlive(slot))
            return false;

        // 投递槽位号到主线程，由主线程做完整校验并激活，绝不在回调里做重活
        Application.Current?.Dispatcher.BeginInvoke(
            new Action(() => _activateSlotOnUiThread(slot)));

        // 记录按住去重标记，供后续自动重复 keydown 直接吞掉
        _swallow.MarkDigitSwallowed(vk);
        return true;
    }

    /// <summary>
    /// 数字 keyup 到达时清除按住去重标记；所有 keyup 一律放行，
    /// 尤其不能吞 Win keyup，否则系统 Win 键状态卡住会导致 Alt+I 等热键失效。
    /// </summary>
    private bool HandleKeyUp(int vk)
    {
        _swallow.OnDigitKeyUp(vk);
        return false;
    }

    // 用 GetAsyncKeyState 读实时按键状态（比 GetKeyState 在钩子里更可靠）
    private static bool IsWinDown() => IsAsyncDown(NativeMethods.VK_LWIN) || IsAsyncDown(NativeMethods.VK_RWIN);

    private static bool HasOtherModifiers() =>
        IsAsyncDown(NativeMethods.VK_SHIFT) || IsAsyncDown(NativeMethods.VK_CONTROL) || IsAsyncDown(NativeMethods.VK_MENU);

    private static bool IsAsyncDown(int vk) => (NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0;

    public void Dispose() => Uninstall();
}
