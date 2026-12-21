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

        // 解析呼出键配置，失败回退默认 Alt+I
        var parsed = HotkeyParser.TryParse(_appSettings.Modifiers, _appSettings.Key);
        if (parsed is not null)
        {
            _hotkeyMods = parsed.Value.mods;
            _hotkeyVk = parsed.Value.vk;
        }

        // 共享的内存存储：别名 / 槽位
        var aliases = new AliasStore();
        var slots = new SlotStore();

        _launcher = new LauncherWindow(aliases, slots);

        _tray = new TrayService();
        _tray.ShowRequested += ShowLauncher;
        _tray.SettingsRequested += OpenSettings;
        _tray.ExitRequested += () => Shutdown();

        _hotkey = new HotkeyService(_launcher);
        _hotkey.HotkeyPressed += ShowLauncher;
        _hotkey.RegistrationFailed += msg => _tray.Notify(msg);
        _hotkey.Register(_hotkeyMods, _hotkeyVk);

        // Win+0..9 槽位拦截：回调投递到主线程后执行激活（组合拳）
        _slotHook = new LowLevelKeyboardHook(slots, hwnd => WindowActivator.Activate(hwnd));
        if (!_slotHook.Install())
            _tray.Notify("Win+数字 槽位钩子安装失败，槽位功能不可用。");
    }

    private void ShowLauncher() => _launcher?.Popup();

    private void OpenSettings()
    {
        var win = new SettingsWindow(
            _hotkeyMods, _hotkeyVk,
            TryChangeHotkey,
            SaveHotkey);
        win.ShowDialog();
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
        _settings.Save(_appSettings);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _slotHook?.Dispose();
        _hotkey?.Dispose();
        _tray?.Dispose();
        base.OnExit(e);
    }
}
