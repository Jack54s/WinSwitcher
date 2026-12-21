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

        var settings = new SettingsStore(AppContext.BaseDirectory);

        _launcher = new LauncherWindow();

        _tray = new TrayService();
        _tray.ShowRequested += ShowLauncher;
        _tray.ExitRequested += () => Shutdown();

        _hotkey = new HotkeyService(_launcher);
        _hotkey.HotkeyPressed += ShowLauncher;
        _hotkey.RegistrationFailed += msg => _tray.Notify(msg);

        var cfg = settings.Load();
        var (mods, vk) = ParseHotkey(cfg);
        _hotkey.Register(mods, vk);
    }

    private void ShowLauncher() => _launcher?.Popup();

    private static (uint mods, uint vk) ParseHotkey(AppSettings cfg)
    {
        uint mods = 0;
        foreach (var part in cfg.Modifiers.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            mods |= part.ToLowerInvariant() switch
            {
                "alt" => NativeMethods.MOD_ALT,
                "ctrl" or "control" => NativeMethods.MOD_CONTROL,
                "shift" => NativeMethods.MOD_SHIFT,
                "win" => NativeMethods.MOD_WIN,
                _ => 0
            };
        }

        uint vk = KeyToVirtualKey(cfg.Key);
        if (mods == 0 || vk == 0)
            return (NativeMethods.MOD_ALT, (uint)KeyInterop.VirtualKeyFromKey(Key.I)); // 回退默认 Alt+I
        return (mods, vk);
    }

    private static uint KeyToVirtualKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return 0;
        if (key.Length == 1 && char.IsLetter(key[0]))
            return (uint)char.ToUpperInvariant(key[0]);
        if (Enum.TryParse<Key>(key, ignoreCase: true, out var parsed))
            return (uint)KeyInterop.VirtualKeyFromKey(parsed);
        return 0;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _hotkey?.Dispose();
        _tray?.Dispose();
        base.OnExit(e);
    }
}
