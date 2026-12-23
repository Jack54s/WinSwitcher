using System.Windows;
using System.Windows.Input;
using WinSwitcher.Native;
using WinSwitcher.Services;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace WinSwitcher.Views;

/// <summary>
/// 呼出键设置窗口。录制组合键 → 点保存时尝试注册 → 成功才持久化并回调 App。
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly Func<uint, uint, bool> _tryRegister; // 尝试注册新键（App 处理，失败会恢复旧键）
    private readonly Action<uint, uint> _onSaved;         // 注册成功后保存配置
    private readonly Action? _pauseInputs;                // 录制开始：临时注销全局热键/钩子
    private readonly Action? _resumeInputs;               // 录制结束：恢复

    private uint _currentMods;
    private uint _currentVk;
    private uint _newMods;
    private uint _newVk;
    private bool _recording;

    public SettingsWindow(uint currentMods, uint currentVk,
                          Func<uint, uint, bool> tryRegister, Action<uint, uint> onSaved,
                          Action? pauseInputs = null, Action? resumeInputs = null)
    {
        _currentMods = _newMods = currentMods;
        _currentVk = _newVk = currentVk;
        _tryRegister = tryRegister;
        _onSaved = onSaved;
        _pauseInputs = pauseInputs;
        _resumeInputs = resumeInputs;

        InitializeComponent();
        RefreshKeyText();
        PreviewKeyDown += SettingsWindow_PreviewKeyDown;
        // 录制中窗口失去焦点（切到别的应用、或按 Win+数字触发系统切换）时自动结束录制并恢复
        // 全局热键/钩子，否则暂停状态会一直保持，用户会以为程序坏了（审查 #5）
        Deactivated += (_, _) =>
        {
            if (_recording) StopRecording("录制已取消（窗口失焦），快捷键未改变");
        };
        // 录制热键时禁用输入法，避免中文输入法把按键变成 ImeProcessed / 全角字符（审查 #8）
        InputMethod.SetIsInputMethodEnabled(this, false);
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void RefreshKeyText()
    {
        CurrentKeyText.Text = HotkeyParser.ToDisplay(_newMods, _newVk);
    }

    private void RecordButton_Click(object sender, RoutedEventArgs e)
    {
        _recording = true;
        _pauseInputs?.Invoke(); // 录制期间暂停全局输入，避免按到当前呼出键时误呼出
        RecordButton.Content = "请按下组合键…";
        StatusText.Text = "按下修饰键 + 主键（如 Ctrl+Shift+I）。单独按 Esc 取消录制。";
        StatusText.Foreground = System.Windows.Media.Brushes.Gray;
    }

    private void SettingsWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 关键：Alt + 字母在 WPF 里 e.Key 是 Key.System，真正的键在 e.SystemKey。
        // 之前拿 e.Key 去转虚拟键码得到 0，误判成"没按修饰键"而报错；
        // 且 Key.System 没被消费时 Alt 会弹出窗口系统菜单（表现为窗口"变形"）。
        // Alt+字母用 SystemKey；输入法处理中的键用 ImeProcessedKey（已禁用输入法，通常不会走到）
        Key key = e.Key == Key.System ? e.SystemKey
                : e.Key == Key.ImeProcessed ? e.ImeProcessedKey
                : e.Key;

        // 即使不在录制，也吞掉 Alt 相关按键，阻止系统菜单弹出导致窗口形态变化
        if (!_recording)
        {
            if (key is Key.LeftAlt or Key.RightAlt) e.Handled = true;
            return;
        }

        if (key == Key.Escape || e.Key == Key.Escape)
        {
            StopRecording("已取消录制，快捷键未改变");
            e.Handled = true;
            return;
        }

        // 修饰键本身按下：只给中性提示并消费，不报错
        if (IsModifier(key))
        {
            StatusText.Text = "继续按住修饰键，再按一个主键（如 K）完成录制。";
            StatusText.Foreground = System.Windows.Media.Brushes.Gray;
            e.Handled = true;
            return;
        }

        // 用 Win32 GetKeyState 读修饰键（Phase 0 验证可靠）
        uint mods = NativeMethods.GetCurrentModifiers();
        if (mods == 0)
        {
            StatusText.Text = "请按住 Ctrl / Alt / Shift / Win 之一，再按一个主键。";
            StatusText.Foreground = System.Windows.Media.Brushes.Orange;
            e.Handled = true;
            return;
        }

        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0)
        {
            e.Handled = true;
            return;
        }

        _newMods = mods;
        _newVk = vk;
        StopRecording();
        RefreshKeyText();
        StatusText.Text = "已录制。点「保存」生效；若该组合被占用会提示换键。";
        StatusText.Foreground = System.Windows.Media.Brushes.Green;
        e.Handled = true;
    }

    /// <summary>结束录制并恢复全局输入；cancelStatus 非空时同步更新状态文案，避免失焦/取消后仍停留在录制提示。</summary>
    private void StopRecording(string? cancelStatus = null)
    {
        _recording = false;
        _resumeInputs?.Invoke();
        RecordButton.Content = "录制新组合键";
        if (cancelStatus is not null)
        {
            StatusText.Text = cancelStatus;
            StatusText.Foreground = System.Windows.Media.Brushes.Gray;
        }
    }

    private static bool IsModifier(Key key) =>
        key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin
            or Key.CapsLock or Key.NumLock;

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_newMods == _currentMods && _newVk == _currentVk)
        {
            Close();
            return;
        }

        // 尝试注册；失败时 App 内部恢复旧键，这里提示用户
        if (!_tryRegister(_newMods, _newVk))
        {
            StatusText.Text = "该组合键注册失败（可能被占用），请换一个。";
            StatusText.Foreground = System.Windows.Media.Brushes.Red;
            return;
        }

        _onSaved(_newMods, _newVk);
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
