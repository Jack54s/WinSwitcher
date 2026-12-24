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
/// 写盘采用「副本修改 + 先落盘成功再替换内存」，保证保存失败不污染内存状态（审查 #1）。
/// </summary>
public sealed class FileAliasStore
{
    private readonly string _path;
    // 别名大小写敏感：abc 与 Abc 是不同别名（用户确认，审查 #6c）
    private Dictionary<string, FileAliasEntry> _aliases = new(StringComparer.Ordinal);

    // JsonStringEnumConverter 写出类型名（可读、不随枚举顺序变化），
    // 默认 allowIntegerValues=true，仍能读回旧的数字枚举值（审查 #9）。
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public FileAliasStore(string configDirectory)
    {
        _path = Path.Combine(configDirectory, "file_aliases.json");
        Load();
    }

    /// <summary>别名校验规则与窗口别名一致（关键字符不得出现在别名中）。</summary>
    public static bool IsValidAlias(string alias) => AliasStore.IsValidAlias(alias);

    /// <summary>网址校验：必须是绝对 http/https URL 且主机非空。</summary>
    public static bool IsValidUrl(string s) =>
        Uri.TryCreate(s, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && !string.IsNullOrWhiteSpace(uri.Host);

    /// <summary>配置条数（O(1)，避免仅为取数量而全量排序，审查 #15）。</summary>
    public int Count => _aliases.Count;

    /// <summary>所有映射的快照，按别名排序。</summary>
    public IReadOnlyList<KeyValuePair<string, FileAliasEntry>> GetAll() =>
        _aliases.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList();

    /// <summary>精确取；不存在返回 null（大小写敏感）。</summary>
    public FileAliasEntry? Get(string alias) =>
        _aliases.TryGetValue(alias, out var entry) ? entry : null;

    /// <summary>按别名过滤：精确命中优先（大小写敏感），其次别名包含（大小写不敏感方便搜索），
    /// 部分匹配按别名排序，结果稳定。</summary>
    public IReadOnlyList<KeyValuePair<string, FileAliasEntry>> Filter(string alias)
    {
        if (string.IsNullOrEmpty(alias))
            return GetAll();

        var exact = _aliases.Where(kv => string.Equals(kv.Key, alias, StringComparison.Ordinal));
        var partial = _aliases.Where(kv => !string.Equals(kv.Key, alias, StringComparison.Ordinal)
                                           && kv.Key.Contains(alias, StringComparison.OrdinalIgnoreCase))
                              .OrderBy(kv => kv.Key, StringComparer.Ordinal);
        return exact.Concat(partial).ToList();
    }

    /// <summary>设置（覆盖同名，大小写敏感）；仅在落盘成功后替换内存，失败返回 false 且内存不变（审查 #1）。</summary>
    public bool Set(string alias, FileAliasEntry entry)
    {
        if (!IsValidAlias(alias) || entry is null || string.IsNullOrWhiteSpace(entry.Target))
            return false;

        var copy = new Dictionary<string, FileAliasEntry>(_aliases, StringComparer.Ordinal) { [alias] = entry };
        if (!Save(copy)) return false;
        _aliases = copy;
        return true;
    }

    /// <summary>删除。仅在落盘成功后替换内存，失败返回 false 且内存不变。</summary>
    public bool Remove(string alias)
    {
        if (!_aliases.ContainsKey(alias)) return false;

        var copy = new Dictionary<string, FileAliasEntry>(_aliases, StringComparer.Ordinal);
        copy.Remove(alias);
        if (!Save(copy)) return false;
        _aliases = copy;
        return true;
    }

    public bool Contains(string alias) => _aliases.ContainsKey(alias);

    private void Load()
    {
        if (!File.Exists(_path)) return;
        try
        {
            var json = File.ReadAllText(_path);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;

            var result = new Dictionary<string, FileAliasEntry>(StringComparer.Ordinal);
            int bad = 0;
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                // 每条记录单独容错：单条损坏不该清空全部别名（审查 #9）
                try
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
                    else
                    {
                        bad++;
                    }
                }
                catch
                {
                    bad++;
                }
            }
            if (bad > 0)
                BackupCorrupted();
            _aliases = result;
        }
        catch
        {
            // 整个文件无法解析（如 JSON 语法错误）：先备份再以空表启动，避免下次保存覆盖原件
            BackupCorrupted();
            _aliases = new Dictionary<string, FileAliasEntry>(StringComparer.Ordinal);
        }
    }

    /// <summary>把损坏的配置文件另存为 .bak，方便用户找回，避免被后续保存覆盖。</summary>
    private void BackupCorrupted()
    {
        try
        {
            if (!File.Exists(_path)) return;
            string bak = _path + ".bak";
            if (!File.Exists(bak))
                File.Copy(_path, bak, overwrite: false);
        }
        catch { /* 备份失败不影响启动 */ }
    }

    private bool Save(Dictionary<string, FileAliasEntry> data)
    {
        string? tempPath = null;
        try
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            tempPath = _path + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(data, JsonOpts));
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
