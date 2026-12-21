using System.IO;
using System.Text.Json;

namespace WinSwitcher.Services;

/// <summary>呼出键的可持久化设置。默认 Alt+I。</summary>
public sealed class AppSettings
{
    /// <summary>修饰键：alt / ctrl / shift / win 或其组合（用 + 连接）。</summary>
    public string Modifiers { get; set; } = "alt";

    /// <summary>主键，如 "I"、"Space"、"F1"。</summary>
    public string Key { get; set; } = "I";
}

/// <summary>
/// 读写全局设置。绿色版（程序目录含 portable 标记）配置随程序目录，
/// 否则用 %APPDATA%/WinSwitcher/。
/// </summary>
public sealed class SettingsStore
{
    private readonly string _configDir;
    private readonly string _settingsPath;
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public SettingsStore(string appDirectory)
    {
        bool portable = File.Exists(Path.Combine(appDirectory, "portable"));
        _configDir = portable
            ? Path.Combine(appDirectory, "config")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinSwitcher");

        Directory.CreateDirectory(_configDir);
        _settingsPath = Path.Combine(_configDir, "settings.json");
    }

    public string ConfigDirectory => _configDir;

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var json = File.ReadAllText(_settingsPath);
                return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
            }
        }
        catch
        {
            // 配置损坏时回退默认值
        }
        return new AppSettings();
    }

    public void Save(AppSettings settings)
    {
        try
        {
            File.WriteAllText(_settingsPath, JsonSerializer.Serialize(settings, JsonOpts));
        }
        catch
        {
            // 保存失败不影响运行
        }
    }
}
