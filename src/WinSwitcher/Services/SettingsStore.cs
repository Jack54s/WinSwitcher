using System.IO;
using System.Text.Json;

namespace WinSwitcher.Services;

/// <summary>呼出键的可持久化设置。默认 Alt+I。</summary>
public sealed class AppSettings
{
    /// <summary>修饰键：alt / ctrl / shift / win 或其组合（用 + 连接）。</summary>
    public string Modifiers { get; set; } = "alt";

    /// <summary>主键名称（向后兼容旧配置；新配置以 VkCode 为准）。</summary>
    public string Key { get; set; } = "I";

    /// <summary>
    /// 主键虚拟键码。直接存数字，避免名称字符串往返解析不一致（方向键/小键盘/OEM 键）。
    /// 0 表示旧配置，回退到 Key 字符串解析。
    /// </summary>
    public int VkCode { get; set; }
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

        _settingsPath = Path.Combine(_configDir, "settings.json");

        // 目录创建放进 try：绿色版程序目录只读时不应在启动时抛异常（审查 #11）
        try
        {
            Directory.CreateDirectory(_configDir);
        }
        catch
        {
            // 配置目录不可写：Load/Save 会各自失败并回退默认值，不影响程序启动
        }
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

    /// <summary>原子写入并返回是否成功，失败时调用方可给出可见反馈（审查 #11）。</summary>
    public bool Save(AppSettings settings)
    {
        string? tempPath = null;
        try
        {
            Directory.CreateDirectory(_configDir);
            tempPath = _settingsPath + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(settings, JsonOpts));
            // 原子替换：崩溃时不会留下半截 JSON
            File.Move(tempPath, _settingsPath, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (tempPath is not null)
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* 清理失败忽略 */ }
            }
        }
    }
}
