using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using WinSwitcher.Native;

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
    private sealed record FileEntry(ImageSource? Icon, long CachedAt);

    private static readonly ConcurrentDictionary<int, Entry> Cache = new();
    // UWP 宿主（ApplicationFrameHost.exe）可同时承载多个不同应用，按宿主 PID 缓存会让多个应用串图串名：
    // 这类窗口改按顶层 HWND 独立缓存，HostPids 标记宿主 PID（审查 #3）。
    private static readonly ConcurrentDictionary<nint, Entry> HwndCache = new();
    private static readonly ConcurrentDictionary<int, byte> HostPids = new();
    private static readonly ConcurrentDictionary<string, FileEntry> FileCache = new(StringComparer.OrdinalIgnoreCase);
    private const long TtlTicks = TimeSpan.TicksPerMinute;       // 成功图标缓存 1 分钟
    private const long FailTtlTicks = TimeSpan.TicksPerSecond * 10; // 失败结果只缓存 10 秒，避免永久缓存一次失败（审查 #低）

    /// <summary>带 TTL 的文件/目标图标缓存：成功缓存 1 分钟、失败缓存 10 秒。</summary>
    private static ImageSource? GetOrExtract(string key, Func<string, ImageSource?> extractor)
    {
        long now = DateTime.UtcNow.Ticks;
        if (FileCache.TryGetValue(key, out var cached))
        {
            long ttl = cached.Icon is not null ? TtlTicks : FailTtlTicks;
            if (now - cached.CachedAt < ttl)
                return cached.Icon;
        }
        ImageSource? icon;
        try { icon = extractor(key); }
        catch { icon = null; }
        FileCache[key] = new FileEntry(icon, now);
        return icon;
    }

    /// <summary>一次取进程名与图标；拿不到时进程名为空、图标为 null。
    /// 传入 hWnd 可在读不到 exe 路径（提权进程）时从窗口直接取图标兜底。</summary>
    public static (string name, ImageSource? icon) Get(int pid, nint hWnd = 0)
    {
        long now = DateTime.UtcNow.Ticks;
        bool isHost = HostPids.ContainsKey(pid);

        // 已识别为 UWP 宿主：按顶层 HWND 独立查缓存，绝不用宿主 pid 命中（否则多个 UWP 应用串图串名）
        if (isHost)
        {
            if (hWnd != 0 && HwndCache.TryGetValue(hWnd, out var hwndCached) && now - hwndCached.CachedAt < TtlTicks)
                return (hwndCached.Name, hwndCached.Icon);
        }
        else if (Cache.TryGetValue(pid, out var cached) && now - cached.CachedAt < TtlTicks)
        {
            return (cached.Name, cached.Icon);
        }

        string name = string.Empty;
        ImageSource? icon = null;
        string? path = null;
        int iconPid = pid;

        try
        {
            using var proc = Process.GetProcessById(pid);
            name = proc.ProcessName;
            // 优先 QueryFullProcessImageName：任务管理器等提权进程 MainModule 会「拒绝访问」，
            // 而前者只需 PROCESS_QUERY_LIMITED_INFORMATION，普通权限即可拿到完整 exe 路径。
            path = GetProcessImagePath(pid) ?? SafeMainModulePath(proc);
        }
        catch
        {
            // 系统进程 / 权限不足 / 进程已退出
        }

        bool appFrameHost = IsAppFrameHost(path);
        if (appFrameHost)
            HostPids[pid] = 0; // 标记宿主，后续该 pid 均按 HWND 区分缓存

        // UWP 应用（如「设置」）的顶层窗口属于 ApplicationFrameHost.exe，
        // 图标是框架通用图标；真实应用图标在 Windows.UI.Core.CoreWindow 子窗口的进程里
        // （如 SystemSettings.exe → 齿轮）。改从那个进程取路径与图标。
        if (hWnd != 0 && appFrameHost)
        {
            int realPid = FindCoreWindowPid(hWnd);
            if (realPid > 0 && realPid != pid)
            {
                try
                {
                    using var realProc = Process.GetProcessById(realPid);
                    string? realPath = GetProcessImagePath(realPid) ?? SafeMainModulePath(realProc);
                    if (!string.IsNullOrEmpty(realPath))
                    {
                        name = realProc.ProcessName;
                        path = realPath;
                        iconPid = realPid;
                    }
                }
                catch { /* 真实进程已退出，沿用框架图标 */ }
            }
        }

        if (!string.IsNullOrEmpty(path))
            // UWP/MSIX 应用优先取包内 AppxManifest 的 Square44x44Logo（任务栏/任务管理器同源）；
            // 这类 exe 往往没有内嵌图标资源（如 DevToys.exe），ExtractAssociatedIcon 拿不到正确图标。
            icon = TryGetPackagedAppIcon(path) ?? Extract(path);

        // 提权进程连路径都拿不到时，从窗口 WM_GETICON 直接要图标（不需要进程权限）
        if (icon is null && hWnd != 0)
            icon = GetWindowIcon(hWnd);

        var entry = new Entry(name, icon, now);
        if (appFrameHost)
        {
            // 宿主：只按顶层 HWND 缓存该具体应用；不写 Cache[pid]，也不写共享的其它键
            if (hWnd != 0)
                HwndCache[hWnd] = entry;
        }
        else
        {
            Cache[pid] = entry;
        }
        // 注意：真实应用 pid（iconPid）也不再统一写 Cache，避免同一宿主下不同应用互相覆盖
        return (entry.Name, entry.Icon);
    }

    /// <summary>路径是否为 UWP 应用容器宿主 ApplicationFrameHost.exe。</summary>
    private static bool IsAppFrameHost(string? path) =>
        !string.IsNullOrEmpty(path)
        && string.Equals(Path.GetFileName(path), "ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>从 UWP 顶层窗口的子窗口 Windows.UI.Core.CoreWindow 取真实应用进程 PID。</summary>
    private static int FindCoreWindowPid(nint hWnd)
    {
        int realPid = 0;
        NativeMethods.EnumWindowsProc cb = (child, _) =>
        {
            var sb = new System.Text.StringBuilder(256);
            int n = NativeMethods.GetClassName(child, sb, sb.Capacity);
            if (n > 0 && string.Equals(sb.ToString(), "Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase))
            {
                NativeMethods.GetWindowThreadProcessId(child, out uint pid);
                if (pid != 0) { realPid = (int)pid; return false; } // 找到即停止
            }
            return true;
        };
        try { NativeMethods.EnumChildWindows(hWnd, cb, IntPtr.Zero); }
        catch { /* 忽略 */ }
        return realPid;
    }

    /// <summary>通过 WM_GETICON 取窗口图标；返回窗口自有的 HICON，调用方不要 DestroyIcon。</summary>
    private static ImageSource? GetWindowIcon(nint hWnd)
    {
        foreach (int which in new[] { NativeMethods.ICON_BIG, NativeMethods.ICON_SMALL })
        {
            IntPtr res = NativeMethods.SendMessageTimeout(
                hWnd, NativeMethods.WM_GETICON,
                new IntPtr(which), IntPtr.Zero,
                NativeMethods.SMTO_ABORTIFHUNG, 200, out IntPtr hIcon);
            if (res != IntPtr.Zero && hIcon != IntPtr.Zero)
            {
                try
                {
                    using var icon = Icon.FromHandle(hIcon);
                    return ToFrozen(icon);
                }
                catch { return null; }
            }
        }
        return null;
    }

    /// <summary>用低权限要求的方式取进程完整 exe 路径；失败返回 null。</summary>
    private static string? GetProcessImagePath(int pid)
    {
        IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (hProc == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            return NativeMethods.QueryFullProcessImageName(hProc, 0, sb, ref size)
                ? sb.ToString()
                : null;
        }
        finally
        {
            NativeMethods.CloseHandle(hProc);
        }
    }

    private static string? SafeMainModulePath(Process proc)
    {
        try { return proc.MainModule?.FileName; }
        catch { return null; }
    }

    /// <summary>仅取图标（保留旧调用兼容）。</summary>
    public static ImageSource? GetIcon(int pid) => Get(pid).icon;

    /// <summary>按路径取文件/文件夹图标（@ 文件别名候选用），按路径缓存。</summary>
    public static ImageSource? GetFileIcon(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        return GetOrExtract(path, p => Directory.Exists(p) ? GetFolderIcon() : Extract(p));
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
        return GetOrExtract(key, _ => key switch
        {
            "__folder__" => GetFolderIcon(),
            "__browser__" => GetDefaultBrowserIcon(),
            _ => Extract(entry.Target)
        });
    }

    /// <summary>用 Shell 取标准文件夹图标（SHGetFileInfo + FILE_ATTRIBUTE_DIRECTORY）。</summary>
    private static ImageSource? GetFolderIcon()
    {
        var shfi = new NativeMethods.SHFILEINFO();
        IntPtr res = NativeMethods.SHGetFileInfo(
            "Folder",
            NativeMethods.FILE_ATTRIBUTE_DIRECTORY,
            out shfi,
            (uint)Marshal.SizeOf<NativeMethods.SHFILEINFO>(),
            NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_SMALLICON | NativeMethods.SHGFI_USEFILEATTRIBUTES);
        if (res == IntPtr.Zero || shfi.hIcon == IntPtr.Zero)
            return null;
        try
        {
            using var icon = Icon.FromHandle(shfi.hIcon);
            return ToFrozen(icon);
        }
        finally
        {
            NativeMethods.DestroyIcon(shfi.hIcon);
        }
    }

    /// <summary>查询系统 .html 关联的默认浏览器并取其图标；失败再回退常见浏览器路径。</summary>
    private static ImageSource? GetDefaultBrowserIcon()
    {
        string? exe = QueryDefaultBrowserExe();
        if (!string.IsNullOrEmpty(exe))
        {
            var icon = Extract(exe);
            if (icon is not null) return icon;
        }

        // 回退：按常见安装路径找第一个存在且有图标的浏览器
        string[] candidates =
        {
            @"C:\Program Files\Google\Chrome\Application\chrome.exe",
            @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
            @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Mozilla Firefox\firefox.exe"
        };
        foreach (var path in candidates)
        {
            if (!File.Exists(path)) continue;
            var icon = Extract(path);
            if (icon is not null) return icon;
        }
        return null;
    }

    /// <summary>AssocQueryString(ASSOCSTR_EXECUTABLE, ".html") 返回默认浏览器 exe 路径。
    /// 第一次 pszOut=null 仅查询所需长度，成功时返回 S_FALSE(1) 而非 S_OK(0)（审查 #7）。</summary>
    private static string? QueryDefaultBrowserExe()
    {
        const int S_OK = 0;
        const int S_FALSE = 1;
        uint size = 0;
        int hr = NativeMethods.AssocQueryString(
            NativeMethods.ASSOCF_NONE, NativeMethods.ASSOCSTR_EXECUTABLE,
            ".html", null, null, ref size);
        if ((hr != S_OK && hr != S_FALSE) || size == 0) return null;

        var sb = new StringBuilder((int)size + 1);
        hr = NativeMethods.AssocQueryString(
            NativeMethods.ASSOCF_NONE, NativeMethods.ASSOCSTR_EXECUTABLE,
            ".html", null, sb, ref size);
        if (hr != S_OK) return null;
        return sb.ToString().Trim('"');
    }

    private static ImageSource? ToFrozen(Icon icon)
    {
        var bmp = Imaging.CreateBitmapSourceFromHIcon(
            icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        bmp.Freeze();
        return bmp;
    }

    /// <summary>
    /// 从 MSIX / UWP 应用包内的 AppxManifest.xml 读取 uap:VisualElements 的 Square44x44Logo，
    /// 按候选列表的显示尺寸（约 22px）挑选最合适的 targetsize/scale 变体 PNG 加载。
    /// 这正是任务栏与任务管理器显示 UWP 应用图标的同源来源——多数 UWP 的 exe 没有内嵌图标资源
    /// （如 DevToys.exe 的 RT_ICON/RT_GROUP_ICON 为空），ExtractAssociatedIcon 只能拿到通用图标。
    /// 非打包应用（无 AppxManifest.xml）直接返回 null，由调用方回退到 Extract。
    /// </summary>
    private static ImageSource? TryGetPackagedAppIcon(string exePath)
    {
        try
        {
            string? dir = Path.GetDirectoryName(exePath);
            if (string.IsNullOrEmpty(dir)) return null;

            // AppxManifest.xml 通常就在 exe 所在目录（包根），最多向上找两层兼容 exe 在子目录的包
            string? manifest = null;
            for (int i = 0; i < 3 && dir is not null; i++)
            {
                var candidate = Path.Combine(dir, "AppxManifest.xml");
                if (File.Exists(candidate)) { manifest = candidate; break; }
                dir = Path.GetDirectoryName(dir);
            }
            if (manifest is null) return null;

            var doc = XDocument.Load(manifest);
            // 用 LocalName 匹配，避免硬编码 uap 命名空间版本（windows10 / windows10.0.19041 等）
            var logoAttr = doc.Descendants()
                .FirstOrDefault(e => e.Name.LocalName == "VisualElements" && e.Attribute("Square44x44Logo") is not null)
                ?.Attribute("Square44x44Logo")?.Value;
            if (string.IsNullOrWhiteSpace(logoAttr)) return null;

            string manifestDir = Path.GetDirectoryName(manifest)!;
            string logoFull = Path.Combine(manifestDir, logoAttr.Replace('/', Path.DirectorySeparatorChar));
            string? logoDir = Path.GetDirectoryName(logoFull);
            string baseName = Path.GetFileNameWithoutExtension(logoFull);
            if (logoDir is null || string.IsNullOrEmpty(baseName)) return null;

            // 22px 显示：优先 32（高分屏清晰），其次 48/24/16，再回退 scale 变体与原始路径；
            // altform-unplated 与任务栏一致（无底盘方块），若不存在则用普通 targetsize
            string[] variants =
            {
                baseName + ".altform-unplated_targetsize-32.png",
                baseName + ".targetsize-32.png",
                baseName + ".altform-unplated_targetsize-48.png",
                baseName + ".targetsize-48.png",
                baseName + ".altform-unplated_targetsize-24.png",
                baseName + ".targetsize-24.png",
                baseName + ".altform-unplated_targetsize-16.png",
                baseName + ".targetsize-16.png",
                baseName + ".scale-200.png",
                baseName + ".scale-100.png",
            };
            // 变体名必须拼上 logo 所在目录（不能用裸文件名，否则会按当前工作目录解析而全部落空）
            var candidates = variants.Select(v => Path.Combine(logoDir, v)).Append(logoFull);
            foreach (var file in candidates)
            {
                if (!File.Exists(file)) continue;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad; // 立即解码入内存，避免锁定包内文件
                bmp.UriSource = new Uri(file, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze(); // 冻结后跨线程安全，与 Extract 一致
                return bmp;
            }
            return null;
        }
        catch { return null; }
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
