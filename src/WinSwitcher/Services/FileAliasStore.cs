using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinSwitcher.Services;

/// <summary>目标类型：文件（可带参数）/ 文件夹 / 网址。</summary>
public enum LaunchTargetType
{
    File,
    Folder,
    Url
}

/// <summary>一条 @别名 映射：类型 + 目标 + 参数（仅文件类型用）。</summary>
public sealed class FileAliasEntry
{
    public LaunchTargetType Type { get; set; } = LaunchTargetType.File;
    public string Target { get; set; } = "";
    /// <summary>命令行参数，仅 Type=File 时有效。</summary>
    public string Arguments { get; set; } = "";

    [JsonIgnore]
    public string DisplayTarget => Target;
}

/// <summary>
/// 持久化 @别名 → FileAliasEntry。与 SettingsStore 同配置目录（支持绿色版），
/// 写入 file_aliases.json，原子替换。改动即时落盘。
/// 兼容旧格式（别名→字符串路径），加载时自动迁移为 File 类型。
/// </summary>
public sealed class FileAliasStore
{
    private readonly string _path;
    private Dictionary<string, FileAliasEntry> _aliases = new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public FileAliasStore(string configDirectory)
    {
        _path = Path.Combine(configDirectory, "file_aliases.json");
        Load();
    }

    /// <summary>别名校验规则与窗口别名一致（关键字符不得出现在别名中）。</summary>
    public static bool IsValidAlias(string alias) => AliasStore.IsValidAlias(alias);

    /// <summary>所有映射的快照，按别名排序。</summary>
    public IReadOnlyList<KeyValuePair<string, FileAliasEntry>> GetAll() =>
        _aliases.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>精确取；不存在返回 null。</summary>
    public FileAliasEntry? Get(string alias) =>
        _aliases.TryGetValue(alias, out var entry) ? entry : null;

    /// <summary>按别名过滤：精确命中优先，其次别名包含。</summary>
    public IReadOnlyList<KeyValuePair<string, FileAliasEntry>> Filter(string alias)
    {
        if (string.IsNullOrEmpty(alias))
            return GetAll();

        var exact = _aliases.Where(kv => string.Equals(kv.Key, alias, StringComparison.OrdinalIgnoreCase));
        var partial = _aliases.Where(kv => !string.Equals(kv.Key, alias, StringComparison.OrdinalIgnoreCase)
                                           && kv.Key.Contains(alias, StringComparison.OrdinalIgnoreCase));
        return exact.Concat(partial).ToList();
    }

    /// <summary>设置（覆盖同名）。成功返回 true。</summary>
    public bool Set(string alias, FileAliasEntry entry)
    {
        if (!IsValidAlias(alias) || entry is null || string.IsNullOrWhiteSpace(entry.Target))
            return false;
        _aliases[alias] = entry;
        return Save();
    }

    /// <summary>删除。存在并删除成功返回 true。</summary>
    public bool Remove(string alias)
    {
        if (!_aliases.Remove(alias))
            return false;
        return Save();
    }

    public bool Contains(string alias) => _aliases.ContainsKey(alias);

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var json = File.ReadAllText(_path);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;

            var result = new Dictionary<string, FileAliasEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (!IsValidAlias(prop.Name)) continue;

                if (prop.Value.ValueKind == JsonValueKind.String)
                {
                    // 旧格式：别名 → 路径字符串，迁移为 File 类型
                    var path = prop.Value.GetString();
                    if (!string.IsNullOrWhiteSpace(path))
                        result[prop.Name] = new FileAliasEntry { Type = LaunchTargetType.File, Target = path };
                }
                else if (prop.Value.ValueKind == JsonValueKind.Object)
                {
                    var entry = prop.Value.Deserialize<FileAliasEntry>(JsonOpts);
                    if (entry is not null && !string.IsNullOrWhiteSpace(entry.Target))
                        result[prop.Name] = entry;
                }
            }
            _aliases = result;
        }
        catch
        {
            // 配置损坏：忽略，用空表启动，避免拖垮程序
        }
    }

    private bool Save()
    {
        string? tempPath = null;
        try
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            tempPath = _path + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(_aliases, JsonOpts));
            File.Move(tempPath, _path, overwrite: true);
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
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* 忽略 */ }
            }
        }
    }
}
