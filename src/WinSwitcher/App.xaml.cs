using System.Windows;
using System.Windows.Input;
using Application = System.Windows.Application;
using WinSwitcher.Native;
using WinSwitcher.Services;
using WinSwitcher.Views;

namespace WinSwitcher;

public partial class App : Application
{
    private static Mutex? _singleInstance;
    private LauncherWindow? _launcher;
    private TrayService? _tray;
    private HotkeyService? _hotkey;
    private LowLevelKeyboardHook? _slotHook;
    private SettingsStore? _settings;
    private AppSettings? _appSettings;
    private bool _settingsOpen; // 设置窗口是否已打开（防重入）

    // 当前呼出键
    private uint _hotkeyMods = NativeMethods.MOD_ALT;
    private uint _hotkeyVk = (uint)KeyInterop.VirtualKeyFromKey(Key.I);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 单实例：已有一个实例在跑则直接退出
        _singleInstance = new Mutex(true, "WinSwitcher_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            Shutdown();
            return;
        }

        _settings = new SettingsStore(AppContext.BaseDirectory);
        _appSettings = _settings.Load();

        // 解析呼出键配置，失败回退默认 Alt+I。
        // 优先用持久化的 VkCode（数字，无损往返）；旧配置 VkCode=0 时回退解析 Key 字符串。
        (uint mods, uint vk)? parsed = null;
        if (_appSettings.VkCode > 0)
            parsed = HotkeyParser.ParseModifiers(_appSettings.Modifiers, (uint)_appSettings.VkCode);
        else
            parsed = HotkeyParser.TryParse(_appSettings.Modifiers, _appSettings.Key);
        if (parsed is not null)
        {
            _hotkeyMods = parsed.Value.mods;
            _hotkeyVk = parsed.Value.vk;
        }

        // 共享的内存存储：别名 / 槽位
        var aliases = new AliasStore();
        var slots = new SlotStore();

        _tray = new TrayService();
        _tray.ShowRequested += ShowLauncher;
        _tray.SettingsRequested += OpenSettings;
        _tray.ExitRequested += () => Shutdown();

        // 激活失败统一用托盘气泡提示（此时输入框通常已隐藏，HintText 不可见）
        _launcher = new LauncherWindow(aliases, slots, msg => _tray.Notify(msg));

        _hotkey = new HotkeyService(_launcher);
        _hotkey.HotkeyPressed += ShowLauncher;
        _hotkey.RegistrationFailed += msg => _tray.Notify(msg);
        _hotkey.Register(_hotkeyMods, _hotkeyVk);

        // Win+0..9 槽位拦截：回调投递到主线程后执行激活（组合拳）
        _slotHook = new LowLevelKeyboardHook(slots, hwnd =>
        {
            var (ok, detail) = WindowActivator.Activate(hwnd);
            if (!ok)
                _tray.Notify($"激活窗口失败（{detail}）。目标可能已关闭或需要管理员权限。");
        });
        if (!_slotHook.Install())
            _tray.Notify("Win+数字 槽位钩子安装失败，槽位功能不可用。");
    }

    private void ShowLauncher()
    {
        // 设置窗口打开期间不呼出输入框（审查 #6）
        if (_settingsOpen) return;
        _launcher?.Popup();
    }

    private void OpenSettings()
    {
        if (_settingsOpen) return; // 防重复打开
        _settingsOpen = true;

        // 设置期间注销呼出键与槽位钩子：避免录制热键时误触发、Win+数字干扰（审查 #6）
        _hotkey?.Unregister();
        _slotHook?.Uninstall();

        try
        {
            var win = new SettingsWindow(
                _hotkeyMods, _hotkeyVk,
                TryChangeHotkey,
                SaveHotkey);
            win.ShowDialog();
        }
        finally
        {
            // 关闭后恢复：用当前（可能已改动的）键值重新注册
            _hotkey?.Register(_hotkeyMods, _hotkeyVk);
            if (_slotHook is not null && !_slotHook.Install())
                _tray?.Notify("Win+数字 槽位钩子恢复失败，请重启程序。");
            _settingsOpen = false;
        }
    }

    /// <summary>
    /// 尝试注册新呼出键；失败则恢复旧键并返回 false。
    /// 注意：ReRegister 在失败时旧键已被注销，这里必须显式恢复。
    /// </summary>
    private bool TryChangeHotkey(uint newMods, uint newVk)
    {
        if (_hotkey is null) return false;

        bool ok = _hotkey.ReRegister(newMods, newVk);
        if (!ok)
        {
            // 恢复旧键
            _hotkey.ReRegister(_hotkeyMods, _hotkeyVk);
            return false;
        }

        _hotkeyMods = newMods;
        _hotkeyVk = newVk;
        return true;
    }

    private void SaveHotkey(uint mods, uint vk)
    {
        if (_settings is null || _appSettings is null) return;
        var (modifierText, keyText) = HotkeyParser.ToConfig(mods, vk);
        _appSettings.Modifiers = modifierText;
        _appSettings.Key = keyText;
        _appSettings.VkCode = (int)vk; // 数字无损，重启后优先用此字段
        if (!_settings.Save(_appSettings))
            _tray?.Notify("设置保存失败（配置目录不可写？），本次改动仅在重启前有效。");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _slotHook?.Dispose();
        _hotkey?.Dispose();
        _tray?.Dispose();
        base.OnExit(e);
    }
}
