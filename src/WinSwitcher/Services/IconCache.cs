using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WinSwitcher.Services;

/// <summary>
/// 按 PID 缓存进程名与图标。候选列表每次呼出都重新枚举窗口，若对每个窗口都
/// Process.GetProcessById + 提取图标会明显卡顿（审查 #13）。缓存命中时零进程查询。
/// 用短 TTL 而非每次查启动时间检测复用——否则缓存失去意义；进程复用在短窗口内极罕见，
/// 且真正的绑定失效由 IsBindingValid 的启动时间校验独立兜底。
/// </summary>
public static class IconCache
{
    private sealed record Entry(string Name, ImageSource? Icon, long CachedAt);

    private static readonly ConcurrentDictionary<int, Entry> Cache = new();
    private static readonly ConcurrentDictionary<string, ImageSource?> FileCache = new(StringComparer.OrdinalIgnoreCase);
    private const long TtlTicks = TimeSpan.TicksPerMinute; // 缓存 1 分钟

    /// <summary>一次取进程名与图标；拿不到时进程名为空、图标为 null。</summary>
    public static (string name, ImageSource? icon) Get(int pid)
    {
        long now = DateTime.UtcNow.Ticks;
        if (Cache.TryGetValue(pid, out var cached) && now - cached.CachedAt < TtlTicks)
            return (cached.Name, cached.Icon);

        string name = string.Empty;
        ImageSource? icon = null;
        string? path = null;

        try
        {
            using var proc = Process.GetProcessById(pid);
            name = proc.ProcessName;
            path = proc.MainModule?.FileName;
        }
        catch
        {
            // 系统进程 / 权限不足 / 进程已退出
        }

        if (!string.IsNullOrEmpty(path))
            icon = Extract(path);

        var entry = new Entry(name, icon, now);
        Cache[pid] = entry;
        return (entry.Name, entry.Icon);
    }

    /// <summary>仅取图标（保留旧调用兼容）。</summary>
    public static ImageSource? GetIcon(int pid) => Get(pid).icon;

    /// <summary>按路径取文件/文件夹图标（@ 文件别名候选用），按路径缓存。</summary>
    public static ImageSource? GetFileIcon(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        return FileCache.GetOrAdd(path, p =>
        {
            try
            {
                // 文件夹用 Shell 的 folder 图标；文件用关联程序图标
                if (Directory.Exists(p))
                {
                    var folderIcon = Icon.ExtractAssociatedIcon(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
                    if (folderIcon is not null)
                    {
                        var bmp = Imaging.CreateBitmapSourceFromHIcon(
                            folderIcon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        bmp.Freeze();
                        return (ImageSource?)bmp;
                    }
                }
                return Extract(p);
            }
            catch
            {
                return null;
            }
        });
    }

    /// <summary>按结构化目标取图标：文件夹用系统文件夹图标，网址用默认浏览器图标，文件用关联图标。</summary>
    public static ImageSource? GetTargetIcon(FileAliasEntry entry)
    {
        if (entry is null) return null;
        string key = entry.Type switch
        {
            LaunchTargetType.Folder => "__folder__",
            LaunchTargetType.Url => "__browser__",
            _ => "file:" + entry.Target
        };
        return FileCache.GetOrAdd(key, k =>
        {
            try
            {
                if (k == "__folder__")
                {
                    // Windows 目录图标即文件夹图标
                    var folderIcon = Icon.ExtractAssociatedIcon(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
                    return folderIcon is null ? null : ToFrozen(folderIcon);
                }
                if (k == "__browser__")
                {
                    // 常见浏览器路径，取第一个存在的图标
                    string[] candidates =
                    {
                        @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                        @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
                        @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                        @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe"
                    };
                    foreach (var exe in candidates)
                    {
                        if (!File.Exists(exe)) continue;
                        var browserIcon = Icon.ExtractAssociatedIcon(exe);
                        if (browserIcon is not null) return ToFrozen(browserIcon);
                    }
                    return null;
                }
                return Extract(entry.Target);
            }
            catch
            {
                return null;
            }
        });
    }

    private static ImageSource? ToFrozen(Icon icon)
    {
        var bmp = Imaging.CreateBitmapSourceFromHIcon(
            icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        bmp.Freeze();
        return bmp;
    }

    private static ImageSource? Extract(string path)
    {
        try
        {
            using var icon = Icon.ExtractAssociatedIcon(path);
            if (icon is null)
                return null;

            var bmp = Imaging.CreateBitmapSourceFromHIcon(
                icon.Handle,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            bmp.Freeze(); // 冻结后跨线程安全，避免绑定时的线程问题
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
