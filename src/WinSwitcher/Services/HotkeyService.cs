using System.Windows;
using System.Windows.Interop;
using WinSwitcher.Native;

namespace WinSwitcher.Services;

/// <summary>
/// 全局热键注册。用一个隐藏窗口接收 WM_HOTKEY。
/// 组合键来自配置（默认 Alt+I），注册失败时回调让 UI 提示用户换键。
/// </summary>
public sealed class HotkeyService : IDisposable
{
    private const int HotkeyId = 1;
    private readonly Window _messageWindow;
    private HwndSource? _source;
    private IntPtr _hwnd;

    public event Action? HotkeyPressed;
    public event Action<string>? RegistrationFailed;

    public HotkeyService(Window messageWindow)
    {
        _messageWindow = messageWindow;
    }

    /// <summary>在窗口句柄就绪后调用。设置 (修饰键, 虚拟键码)。</summary>
    public void Register(uint modifiers, uint virtualKey)
    {
        _hwnd = new WindowInteropHelper(_messageWindow).EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);

        if (!NativeMethods.RegisterHotKey(_hwnd, HotkeyId, modifiers | NativeMethods.MOD_NOREPEAT, virtualKey))
            RegistrationFailed?.Invoke("呼出键注册失败，可能被其他软件占用。请到设置里换一个组合键。");
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            HotkeyPressed?.Invoke();
            handled = true;
        }
        return nint.Zero;
    }

    public void Dispose()
    {
        if (_hwnd != IntPtr.Zero)
            NativeMethods.UnregisterHotKey(_hwnd, HotkeyId);
        _source?.RemoveHook(WndProc);
    }
}
