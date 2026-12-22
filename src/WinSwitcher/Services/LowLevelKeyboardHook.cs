using System.Diagnostics;
using System.Runtime.InteropServices;
using WinSwitcher.Native;
using Application = System.Windows.Application;

namespace WinSwitcher.Services;

/// <summary>
/// 全局低级键盘钩子：拦截 Win+0…Win+9，按槽位绑定决定吞掉/放行。
///
/// 纪律（Phase 0 实测 + 架构 6.1）：
/// - 回调只做极快判定：识别 Win+数字 → 查 SlotStore → 判窗口有效性 → 决定吞掉或放行。
/// - 绝不在回调里激活窗口；判定为"已绑定"时投递到主线程执行 WindowActivator。
/// - 不做文件 IO、不枚举窗口。
///
/// 吞键完整性（审查 #3）：吞掉数字 keydown 后，必须同时吞掉配套的数字 keyup，
/// 以及随后的那一次 Win keyup，否则系统因看不到完整组合、松开 Win 时可能弹出开始菜单。
/// 同时只拦截"纯 Win+数字"，排除带 Ctrl/Shift/Alt 的组合（如 Win+Shift+数字 打开新实例）。
/// </summary>
public sealed class LowLevelKeyboardHook : IDisposable
{
    private readonly SlotStore _slots;
    private readonly Action<nint> _activateOnUiThread; // 主线程执行激活
    private IntPtr _hookHandle = IntPtr.Zero;
    private NativeMethods.HookProc? _hookProc; // 保持引用，防止被 GC 回收

    // 已吞掉、等待配套 keyup 的数字 vk 集合；用集合支持快速连续按两个不同数字时各自吞掉 keyup
    private readonly HashSet<int> _swallowedDigitVks = new();
    // 刚吞过组合：接下来的那一次 Win keyup 需要吞掉，防止弹开始菜单
    private bool _suppressNextWinKeyUp;

    public LowLevelKeyboardHook(SlotStore slots, Action<nint> activateOnUiThread)
    {
        _slots = slots;
        _activateOnUiThread = activateOnUiThread;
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
        _swallowedDigitVks.Clear();
        _suppressNextWinKeyUp = false;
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
        // ① 配套吞掉我们已拦截数字键的 keyup（此处先记住，keyup 时再处理）
        // ② 纯 Win+数字 判定
        if (vk < 0x30 || vk > 0x39)      // 主键盘区 0-9
            return false;
        if (!IsWinDown() || HasOtherModifiers())
            return false;

        int slot = vk - 0x30;

        // 快速路径：槽位无绑定 → 直接放行（最常见情况，零额外开销）
        if (!_slots.HasBinding(slot))
            return false;

        // 校验窗口仍有效；失效则由 SlotStore 清除并放行
        if (!_slots.IsSlotBindingValid(slot))
            return false;

        nint target = _slots.Get(slot)!.Handle;

        // 投递到主线程激活，绝不在回调里做
        Application.Current?.Dispatcher.BeginInvoke(
            new Action(() => _activateOnUiThread(target)));

        // 记录吞键状态：数字 keyup 与随后一次 Win keyup 都要吞掉
        _swallowedDigitVks.Add(vk);
        _suppressNextWinKeyUp = true;
        return true;
    }

    /// <summary>返回 true 表示吞掉按键。</summary>
    private bool HandleKeyUp(int vk)
    {
        // ① 配套吞掉数字 keyup（每个数字只吞一次）
        if (_swallowedDigitVks.Remove(vk))
            return true;

        // ② 吞掉随后的那一次 Win keyup，防止系统因组合不完整而弹开始菜单
        if (_suppressNextWinKeyUp && (vk == NativeMethods.VK_LWIN_UP || vk == NativeMethods.VK_RWIN_UP))
        {
            _suppressNextWinKeyUp = false;
            return true;
        }

        return false;
    }

    // 用 GetAsyncKeyState 读实时按键状态（比 GetKeyState 在钩子里更可靠）
    private static bool IsWinDown() => IsAsyncDown(NativeMethods.VK_LWIN) || IsAsyncDown(NativeMethods.VK_RWIN);

    private static bool HasOtherModifiers() =>
        IsAsyncDown(NativeMethods.VK_SHIFT) || IsAsyncDown(NativeMethods.VK_CONTROL) || IsAsyncDown(NativeMethods.VK_MENU);

    private static bool IsAsyncDown(int vk) => (NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0;

    public void Dispose() => Uninstall();
}
