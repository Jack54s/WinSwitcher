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
    private AliasStore? _aliases;
    private SlotStore? _slots;
    private Window? _hotkeyMessageWindow;   // 常驻隐藏窗口，仅用于接收全局热键消息（不随呼出窗口销毁）
    private LauncherWindow? _activeLauncher;   // 当前（可能已隐藏）的呼出窗口
    private LauncherWindow? _standbyLauncher;  // 预创建的干净备用窗口，下次呼出直接使用
    private TrayService? _tray;
    private HotkeyService? _hotkey;
    private LowLevelKeyboardHook? _slotHook;
    private SettingsStore? _settings;
    private AppSettings? _appSettings;
    private FileAliasStore? _fileAliases;
    private SettingsWindow? _settingsWindow;
    private FileAliasSettingsWindow? _fileAliasWindow;
    private bool _inputsPaused; // 是否因录制热键而临时暂停了全局输入

    // 当前呼出键
    private uint _hotkeyMods = NativeMethods.MOD_ALT;
    private uint _hotkeyVk = (uint)KeyInterop.VirtualKeyFromKey(Key.I);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 呼出窗口每次重建，不能让「最后一个窗口关闭」导致整个程序退出
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // 清除从宿主终端继承的 Electron/Node 注入变量：若本程序由带这些变量的环境启动
        // （如 IDE 集成终端），ShellExecute 打开 .md/.sql 等关联到 Electron 应用（Typora/VSCode）
        // 的文件时，ELECTRON_RUN_AS_NODE=1 会让目标程序以 Node 模式把文件内容当脚本执行而报错退出。
        // 清掉后由 Shell 启动的子程序获得与资源管理器双击一致的干净环境（审查 #2-文件打开）。
        Environment.SetEnvironmentVariable("ELECTRON_RUN_AS_NODE", null);
        Environment.SetEnvironmentVariable("NODE_OPTIONS", null);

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
            parsed = HotkeyParser.TryParseLegacy(_appSettings.Modifiers, _appSettings.Key);
        if (parsed is not null)
        {
            _hotkeyMods = parsed.Value.mods;
            _hotkeyVk = parsed.Value.vk;
        }

        // 共享的内存存储：别名 / 槽位；文件别名持久化（与 settings.json 同目录）
        _aliases = new AliasStore();
        _slots = new SlotStore();
        _fileAliases = new FileAliasStore(_settings.ConfigDirectory);

        _tray = new TrayService();
        _tray.ShowRequested += ShowLauncher;
        _tray.SettingsRequested += OpenSettings;
        _tray.FileAliasesRequested += OpenFileAliases;
        _tray.ExitRequested += () => Shutdown();

        // 全局热键挂在一个常驻隐藏窗口上，与呼出窗口解耦（呼出窗口每次重建）
        _hotkeyMessageWindow = new Window();
        _hotkey = new HotkeyService(_hotkeyMessageWindow);
        _hotkey.HotkeyPressed += ShowLauncher;
        _hotkey.RegistrationFailed += msg => _tray.Notify(msg);
        _hotkey.Register(_hotkeyMods, _hotkeyVk);

        // 预创建一个干净备用窗口，保证首次呼出也是毫秒级
        _standbyLauncher = CreateLauncher();

        // Win+0..9 槽位拦截：回调只做轻量存活判定，主线程激活前做完整校验（含启动时间）并激活
        _slotHook = new LowLevelKeyboardHook(_slots, slot =>
        {
            // 完整校验（含启动时间）失效则清除绑定并放弃激活；
            // 注意此时数字 keydown 已在回调层吞掉，不会再触发系统默认，属可接受的极罕见权衡
            if (!_slots.IsSlotBindingValid(slot)) return;
            nint hwnd = _slots.Get(slot)!.Handle;
            WindowActivator.ActivateWithRecheck(hwnd, detail =>
                _tray.Notify($"激活窗口失败（{detail}）。目标可能已关闭或需要管理员权限。"));
        });
        if (!_slotHook.Install())
            _tray.Notify("Win+数字 槽位钩子安装失败，槽位功能不可用。");
    }

    /// <summary>
    /// 创建一个新的呼出窗口实例（激活失败统一用托盘气泡提示）。
    /// 在预备阶段就 EnsureHandle 预热原生句柄，把建 HWND / SourceInitialized 挪出热键路径；
    /// 窗口保持隐藏不 Show，内容（窗口枚举、清空输入、居中、渲染）仍在 Popup 时按当下实况刷新，
    /// 不会因预热而显示过期内容（审查 #4）。
    /// </summary>
    private LauncherWindow CreateLauncher()
    {
        var win = new LauncherWindow(_aliases!, _slots!, _fileAliases!, msg => _tray?.Notify(msg));
        new System.Windows.Interop.WindowInteropHelper(win).EnsureHandle();
        return win;
    }

    private void ShowLauncher()
    {
        // 每次呼出都换用一个全新 HWND：DWM 合成表面必然是全新的，
        // 不可能残留上一页列表或旧的输入文本/光标位置（彻底消除跳转与光标位移闪烁）。
        // 关闭上一次的窗口，启用预创建的干净备用实例。
        _activeLauncher?.Close();
        _activeLauncher = _standbyLauncher ?? CreateLauncher();
        _standbyLauncher = null;
        _activeLauncher.Popup();

        // 空闲时再预备下一个干净实例，不拖慢本次呼出
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
            new Action(() => _standbyLauncher ??= CreateLauncher()));
    }

    /// <summary>呼出键设置窗口：非模态，可与其他窗口并存，重复点击只激活已有窗口。</summary>
    private void OpenSettings()
    {
        if (_settingsWindow is not null)
        {
            _settingsWindow.Activate();
            return;
        }

        var win = new SettingsWindow(
            _hotkeyMods, _hotkeyVk,
            TryChangeHotkey,
            SaveHotkey,
            PauseGlobalInputs,
            ResumeGlobalInputs);
        _settingsWindow = win;
        win.Closed += (_, _) =>
        {
            _settingsWindow = null;
            ResumeGlobalInputs(); // 兜底：若录制中直接关窗，确保恢复
        };
        win.Show(); // 非模态，不阻塞其他窗口与输入框
    }

    /// <summary>文件别名配置窗口：同样非模态、可并存。</summary>
    private void OpenFileAliases()
    {
        if (_fileAliasWindow is not null)
        {
            _fileAliasWindow.Activate();
            return;
        }
        if (_fileAliases is null) return;

        var win = new FileAliasSettingsWindow(_fileAliases);
        _fileAliasWindow = win;
        win.Closed += (_, _) => _fileAliasWindow = null;
        win.Show();
    }

    /// <summary>录制热键期间临时注销呼出键与槽位钩子，避免录制组合键时误触发。</summary>
    private void PauseGlobalInputs()
    {
        if (_inputsPaused) return;
        _inputsPaused = true;
        _hotkey?.Unregister();
        _slotHook?.Uninstall();
    }

    /// <summary>录制结束后恢复呼出键与槽位钩子（用当前可能已改动的键值）。</summary>
    private void ResumeGlobalInputs()
    {
        if (!_inputsPaused) return;
        _hotkey?.Register(_hotkeyMods, _hotkeyVk);
        if (_slotHook is not null && !_slotHook.Install())
            _tray?.Notify("Win+数字 槽位钩子恢复失败，请重启程序。");
        _inputsPaused = false;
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
